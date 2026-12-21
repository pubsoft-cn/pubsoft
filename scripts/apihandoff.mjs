#!/usr/bin/env node
/**
 * PubSoft agent handoff generator — projects machine-readable API documentation into
 * deterministic artifacts for UI-design agents and LLM consumption.
 *
 * Inputs are independent and at least one is required:
 *   --catalog <url|file>       PubSoft.AspNetCore.Docs catalog (/docs/catalog)
 *   --edge-openapi <url|file>  PubSoft Edge OpenAPI document (/edge/openapi.json)
 *
 * Output:
 *   api-facts.json    transport-level facts, deduplicated structural types, explicit unknowns
 *   ui-handoff.json   resource-oriented projection with confidence/evidence metadata
 *   api-handoff.md    low-noise markdown summary suitable for prompts
 *
 *   node apihandoff.mjs --catalog catalog.json --edge-openapi edge.json --out artifacts/api
 *
 * Options:
 *   -o, --out <dir>                    output directory (default api-handoff)
 *   --header 'Authorization: Bearer …' send a header when loading http(s) inputs
 *   --wire-naming camelCase|preserve|unknown
 *                                      HTTP CLR-property wire-name inference mode
 *                                      (default camelCase; always labeled as inference)
 *   --no-examples                      omit all request/response example payloads
 *
 * The generator never fills unknowns. Inferred projections carry confidence/evidence,
 * and Edge response data remains unknown because EdgeRpcResponse.data is unconstrained.
 * Node >= 18 is required.
 */
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const major = parseInt(process.versions.node, 10);
if (!Number.isFinite(major) || major < 18) {
    console.error(`apihandoff requires Node >= 18 (found ${process.versions.node})`);
    process.exit(1);
}

const [,, ...argv] = process.argv;
if (argv.includes('--help') || argv.includes('-h')) {
    console.log('usage: node apihandoff.mjs [--catalog url|file] [--edge-openapi url|file] [--out dir] [--no-examples]');
    process.exit(0);
}
const opt = (flag, dflt) => { const i = argv.indexOf(flag); return i > -1 ? argv[i + 1] : dflt; };
const catalogSrc = opt('--catalog', null);
const edgeSrc = opt('--edge-openapi', null);
const outDir = opt('--out', opt('-o', 'api-handoff'));
const headerArg = opt('--header', null);
const wireNaming = opt('--wire-naming', 'camelCase');
const includeExamples = !argv.includes('--no-examples');

if (!catalogSrc && !edgeSrc) {
    console.error('usage: node apihandoff.mjs [--catalog url|file] [--edge-openapi url|file] [--out dir]');
    process.exit(1);
}
if (!['camelCase', 'preserve', 'unknown'].includes(wireNaming)) {
    console.error(`--wire-naming must be camelCase|preserve|unknown, got ${wireNaming}`);
    process.exit(1);
}

const headers = {};
if (headerArg) {
    const i = headerArg.indexOf(':');
    if (i <= 0) {
        console.error('--header must use the form "Name: value"');
        process.exit(1);
    }
    headers[headerArg.slice(0, i).trim()] = headerArg.slice(i + 1).trim();
}

async function loadJson(src, kind) {
    if (!/^https?:/.test(src)) {
        try { return JSON.parse(readFileSync(src, 'utf8')); }
        catch (e) { console.error(`cannot read ${kind} file ${src}: ${e.message}`); process.exit(1); }
    }
    let res;
    try { res = await fetch(src, { headers }); }
    catch (e) { console.error(`${kind} unreachable: ${src} — ${e.message}`); process.exit(1); }
    const ct = res.headers.get('content-type') || '';
    if (!res.ok || !ct.includes('json')) {
        console.error(`${kind} endpoint returned HTTP ${res.status} (${ct || 'no content-type'}); ` +
            'docs surfaces are DevelopmentOnly by default — use a dev host, an explicit non-dev opt-in, or --header.');
        process.exit(1);
    }
    return res.json();
}

// ---- deterministic helpers ------------------------------------------------------
function stableStringify(value) {
    if (value === undefined) return 'null';
    if (value === null || typeof value !== 'object') return JSON.stringify(value);
    if (Array.isArray(value)) return '[' + value.map(stableStringify).join(',') + ']';
    return '{' + Object.keys(value).filter(k => value[k] !== undefined).sort()
        .map(k => JSON.stringify(k) + ':' + stableStringify(value[k])).join(',') + '}';
}
const sha256 = value => createHash('sha256').update(value).digest('hex');
const shortHash = value => sha256(value).slice(0, 10);
const unique = xs => [...new Set(xs.filter(x => x !== null && x !== undefined && x !== ''))].sort();
const camel = s => s ? s[0].toLowerCase() + s.slice(1) : s;
const compact = obj => Object.fromEntries(Object.entries(obj).filter(([, v]) => v !== undefined));

function sortObjectByKey(obj) {
    return Object.fromEntries(Object.keys(obj).sort().map(k => [k, obj[k]]));
}

// ---- type registry ----------------------------------------------------------------
function createRegistry() {
    return {
        types: {},
        objectKeys: new Map(),
        enumKeys: new Map(),
    };
}

function semanticKeyType(t) {
    if (!t || typeof t !== 'object') return t;
    const out = { kind: t.kind };
    if (t.format) out.format = t.format;
    if (t.ref) out.ref = t.ref;
    if (t.nullable === true) out.nullable = true;
    if (t.element) out.element = semanticKeyType(t.element);
    if (t.key) out.key = semanticKeyType(t.key);
    return out;
}

function objectIdentityKey(record, channel) {
    return stableStringify({
        channel,
        kind: 'object',
        open: record.open === true,
        truncated: record.truncated === true,
        truncatedReason: record.truncatedReason,
        fields: (record.fields || []).map(f => ({
            name: f.name,
            wireName: f.wireName,
            wireNameSource: f.wireNameSource,
            required: f.required === true,
            requiredSource: f.requiredSource,
            nullable: f.nullable === true,
            canWrite: f.canWrite,
            type: semanticKeyType(f.type),
        })).sort((a, b) => String(a.wireName ?? a.name).localeCompare(String(b.wireName ?? b.name))),
    });
}

function mergeTypeRecord(existing, incoming, channel) {
    existing.sources = unique([...(existing.sources || []), channel, ...(incoming.sources || [])]);
    existing.clrTypes = unique([...(existing.clrTypes || []), ...(incoming.clrTypes || [])]);
    existing.openApiSchemas = unique([...(existing.openApiSchemas || []), ...(incoming.openApiSchemas || [])]);
    if (!existing.doc && incoming.doc) existing.doc = incoming.doc;
    if (!existing.truncated && incoming.truncated) {
        existing.truncated = true;
        existing.truncatedReason = incoming.truncatedReason;
    }
    if (existing.clrTypes?.length === 0) delete existing.clrTypes;
    if (existing.openApiSchemas?.length === 0) delete existing.openApiSchemas;
}

function internObject(reg, record, channel) {
    const key = objectIdentityKey(record, channel);
    const known = reg.objectKeys.get(key);
    if (known) {
        mergeTypeRecord(reg.types[known], record, channel);
        return known;
    }
    const id = 'T' + shortHash(key);
    if (reg.types[id]) {
        mergeTypeRecord(reg.types[id], record, channel);
    } else {
        record.sources = unique([channel, ...(record.sources || [])]);
        if (record.clrTypes?.length) record.clrTypes = unique(record.clrTypes); else delete record.clrTypes;
        if (record.openApiSchemas?.length) record.openApiSchemas = unique(record.openApiSchemas); else delete record.openApiSchemas;
        reg.types[id] = record;
    }
    reg.objectKeys.set(key, id);
    return id;
}

function internEnum(reg, record, channel) {
    const key = stableStringify({
        channel,
        kind: 'enum',
        values: record.values || [],
        wire: record.wire || 'unknown',
    });
    const known = reg.enumKeys.get(key);
    if (known) {
        mergeTypeRecord(reg.types[known], record, channel);
        return known;
    }
    const id = 'E' + shortHash(key);
    if (reg.types[id]) {
        mergeTypeRecord(reg.types[id], record, channel);
    } else {
        record.sources = unique([channel, ...(record.sources || [])]);
        if (record.clrTypes?.length) record.clrTypes = unique(record.clrTypes); else delete record.clrTypes;
        if (record.openApiSchemas?.length) record.openApiSchemas = unique(record.openApiSchemas); else delete record.openApiSchemas;
        reg.types[id] = record;
    }
    reg.enumKeys.set(key, id);
    return id;
}

// ---- PubSoft.AspNetCore.Docs catalog projection -----------------------------------
function httpWireName(fieldName, explicitJsonName) {
    if (explicitJsonName) return { wireName: explicitJsonName, wireNameSource: 'attribute' };
    if (wireNaming === 'camelCase') return { wireName: camel(fieldName), wireNameSource: 'inferred-aspnet-camelcase' };
    if (wireNaming === 'preserve') return { wireName: fieldName, wireNameSource: 'inferred-clr-name' };
    return { wireName: null, wireNameSource: 'unknown' };
}

function httpPrimitive(node) {
    const clr = String(node.type || '').replace(/\?$/, '');
    const base = compact({
        'String': { kind: 'string' },
        'Char': { kind: 'string', format: 'char' },
        'Boolean': { kind: 'boolean' },
        'Byte': { kind: 'integer', format: 'int32' },
        'SByte': { kind: 'integer', format: 'int32' },
        'Int16': { kind: 'integer', format: 'int32' },
        'UInt16': { kind: 'integer', format: 'int32' },
        'Int32': { kind: 'integer', format: 'int32' },
        'UInt32': { kind: 'integer', format: 'int32' },
        'Int64': { kind: 'integer', format: 'int64' },
        'UInt64': { kind: 'integer', format: 'int64' },
        'Decimal': { kind: 'number', format: 'decimal' },
        'Double': { kind: 'number', format: 'double' },
        'Single': { kind: 'number', format: 'float' },
        'DateTime': { kind: 'datetime', format: 'date-time' },
        'DateTimeOffset': { kind: 'datetime', format: 'date-time' },
        'DateOnly': { kind: 'date', format: 'date' },
        'TimeOnly': { kind: 'time', format: 'time' },
        'Guid': { kind: 'uuid', format: 'uuid' },
        'Uri': { kind: 'string', format: 'uri' },
        'Version': { kind: 'string', format: 'version' },
        'Byte[]': { kind: 'string', format: 'byte' },
    }[clr] ?? { kind: 'opaque' });
    base.clrType = node.clrType || node.type;
    if (node.nullable === true) base.nullable = true;
    return base;
}

function normalizeHttpSchema(node, reg) {
    if (!node || typeof node !== 'object') return { kind: 'opaque', nullable: true };
    switch (node.kind) {
        case 'primitive':
            return httpPrimitive(node);
        case 'enum': {
            const enumRecord = {
                kind: 'enum',
                values: Array.isArray(node.enumValues) ? [...node.enumValues] : [],
                wire: 'unknown',
                clrTypes: node.clrType ? [node.clrType] : [],
                doc: node.doc,
            };
            return compact({ kind: 'enum', ref: internEnum(reg, enumRecord, 'http'), nullable: node.nullable === true || undefined });
        }
        case 'object': {
            const fields = Array.isArray(node.fields) ? node.fields.map(f => {
                const wire = httpWireName(f.name, f.jsonName);
                const type = normalizeHttpSchema(f, reg);
                return compact({
                    name: f.name,
                    wireName: wire.wireName,
                    wireNameSource: wire.wireNameSource,
                    type,
                    required: f.required === true,
                    requiredSource: 'catalog-metadata',
                    nullable: type.nullable === true,
                    canWrite: f.canWrite,
                    doc: f.doc,
                });
            }) : [];
            const record = compact({
                kind: 'object',
                clrTypes: node.clrType ? [node.clrType] : [],
                open: node.open === true || undefined,
                truncated: node.truncated === true || undefined,
                truncatedReason: node.truncatedReason,
                doc: node.doc,
                fields,
            });
            return compact({ kind: 'object', ref: internObject(reg, record, 'http'), nullable: node.nullable === true || undefined });
        }
        case 'array':
            return compact({
                kind: 'array',
                element: normalizeHttpSchema(node.element, reg),
                nullable: node.nullable === true || undefined,
                clrType: node.clrType,
            });
        case 'dictionary':
            return compact({
                kind: 'dictionary',
                key: normalizeHttpSchema(node.key, reg),
                element: normalizeHttpSchema(node.element, reg),
                nullable: node.nullable === true || undefined,
                clrType: node.clrType,
            });
        case 'opaque':
        default:
            return compact({
                kind: 'opaque',
                clrType: node.clrType || node.type,
                nullable: node.nullable === true || undefined,
                truncated: node.truncated === true || undefined,
                truncatedReason: node.truncatedReason,
            });
    }
}

function pathParts(path) {
    return String(path).split('/').filter(Boolean)
        .filter(s => s !== 'api' && !/^v\d+$/i.test(s))
        .map(s => {
            const raw = s.replace(/[{}]/g, '');
            const parts = raw.split(/[^a-zA-Z0-9]+/).filter(Boolean);
            const joined = parts.map((p, i) => i === 0 ? p : p[0].toUpperCase() + p.slice(1)).join('');
            return /^\{.+\}$/.test(s) ? 'by' + (joined[0]?.toUpperCase() || '') + joined.slice(1) : joined;
        })
        .filter(Boolean);
}

function makeOperationIds(ops) {
    const counts = new Map();
    for (const op of ops) {
        const collisionKey = `${op.kind}:${op.http?.method ?? ''}:${op.http?.path ?? ''}:${op.edge?.method ?? ''}`;
        const n = counts.get(op.id) || 0;
        counts.set(op.id, n + 1);
        if (n > 0) op.id = `${op.id}.${shortHash(collisionKey).slice(0, 6)}`;
    }
    return ops;
}

function projectCatalog(catalog, reg) {
    if (!catalog || !Array.isArray(catalog.groups)) {
        console.error('catalog input is not a PubSoft docs catalog (missing "groups")');
        process.exit(1);
    }
    const nonWireSources = new Set(['special', 'services']);
    const ops = [];
    for (const g of catalog.groups) {
        for (const e of g.endpoints || []) {
            const nonHttp = e.method === 'WS' || e.method === 'CONNECT';
            const parts = pathParts(e.path);
            const id = nonHttp
                ? `other.${String(e.method || 'unknown').toLowerCase()}.${parts.join('.') || 'root'}`
                : `http.${String(e.method || 'get').toLowerCase()}.${parts.join('.') || 'root'}`;
            const parameters = (e.parameters || [])
                .filter(p => !nonWireSources.has(String(p.at || 'query').toLowerCase()))
                .map(p => compact({
                    name: p.name,
                    wireName: p.name,
                    wireNameSource: 'endpoint-metadata',
                    in: String(p.at || 'query').toLowerCase(),
                    required: p.required === true,
                    requiredSource: 'catalog-metadata',
                    type: p.schema ? normalizeHttpSchema(p.schema, reg) : compact({ kind: 'opaque', clrType: p.type }),
                    doc: p.doc,
                }));
            ops.push(compact({
                id,
                kind: nonHttp ? 'nonHttp' : 'http',
                http: {
                    method: e.method,
                    path: e.path,
                },
                group: g.name,
                summary: e.summary,
                note: e.note,
                controller: e.controller,
                auth: {
                    label: e.auth || 'unknown',
                    source: 'catalog-label',
                    confidence: 'label-only',
                },
                input: { parameters },
                output: compact({
                    declaredType: e.returns,
                    type: e.responseSchema ? normalizeHttpSchema(e.responseSchema, reg) : undefined,
                }),
                example: includeExamples ? e.example : undefined,
            }));
        }
    }
    return ops;
}

// ---- Edge OpenAPI projection -------------------------------------------------------
function resolveRef(ref) {
    const prefix = '#/components/schemas/';
    return ref?.startsWith(prefix) ? decodeURIComponent(ref.slice(prefix.length)) : null;
}

function openapiComponentKind(schema) {
    if (!schema || typeof schema !== 'object') return 'object';
    if (schema.enum) return 'enum';
    if (schema.type === 'object' || schema.properties) return 'object';
    return schema.type || 'object';
}

function createEdgeContext(edgeDoc, reg) {
    return {
        doc: edgeDoc,
        reg,
        components: edgeDoc.components?.schemas || {},
        componentIds: new Map(),
        building: new Set(),
    };
}

function normalizeOpenApiSchema(schema, ctx, componentName = null) {
    if (!schema || typeof schema !== 'object') return { kind: 'opaque', nullable: true };
    if (Array.isArray(schema.allOf) && schema.allOf.length === 1) {
        const inner = normalizeOpenApiSchema(schema.allOf[0], ctx, componentName);
        if (schema.nullable === true) inner.nullable = true;
        return inner;
    }
    if (schema.$ref) {
        const name = resolveRef(schema.$ref);
        if (!name || !ctx.components[name]) return { kind: 'opaque' };
        if (ctx.building.has(name))
            return { kind: 'opaque', truncated: true, truncatedReason: 'cycle' };
        const target = ctx.components[name];
        const kind = openapiComponentKind(target);
        const id = buildEdgeComponent(ctx, name);
        if (!id) return { kind: 'opaque', truncated: true, truncatedReason: 'unresolved-ref' };
        return compact({
            kind: kind === 'enum' ? 'enum' : 'object',
            ref: id,
            nullable: schema.nullable === true || undefined,
        });
    }
    if (Array.isArray(schema.enum)) {
        const record = {
            kind: 'enum',
            values: [...schema.enum],
            wire: schema.type === 'string' ? 'string' : schema.type === 'integer' || schema.type === 'number' ? 'number' : 'unknown',
            openApiSchemas: componentName ? [componentName] : [],
        };
        return compact({ kind: 'enum', ref: internEnum(ctx.reg, record, 'edgeRpc'), nullable: schema.nullable === true || undefined });
    }
    if (schema.type === 'array') {
        return compact({
            kind: 'array',
            element: normalizeOpenApiSchema(schema.items || {}, ctx),
            nullable: schema.nullable === true || undefined,
        });
    }
    if (schema.type === 'object' || schema.properties) {
        if (!schema.properties && schema.additionalProperties) {
            return compact({
                kind: 'dictionary',
                element: normalizeOpenApiSchema(schema.additionalProperties === true ? {} : schema.additionalProperties, ctx),
                nullable: schema.nullable === true || undefined,
            });
        }
        const record = openapiObjectRecord(schema, ctx, componentName);
        return compact({ kind: 'object', ref: internObject(ctx.reg, record, 'edgeRpc'), nullable: schema.nullable === true || undefined });
    }
    if (schema.type === 'string') {
        const formatKind = schema.format === 'uuid' ? { kind: 'uuid', format: 'uuid' }
            : schema.format === 'date-time' ? { kind: 'datetime', format: 'date-time' }
            : schema.format === 'date' ? { kind: 'date', format: 'date' }
            : schema.format === 'time' ? { kind: 'time', format: 'time' }
            : compact({ kind: 'string', format: schema.format });
        if (schema.nullable === true) formatKind.nullable = true;
        return formatKind;
    }
    if (schema.type === 'integer' || schema.type === 'number' || schema.type === 'boolean') {
        return compact({
            kind: schema.type,
            format: schema.format,
            nullable: schema.nullable === true || undefined,
        });
    }
    if (!schema.type) return { kind: 'opaque', nullable: schema.nullable === true || undefined };
    return compact({ kind: 'opaque', format: schema.type, nullable: schema.nullable === true || undefined });
}

function openapiObjectRecord(schema, ctx, componentName) {
    const required = new Set(Array.isArray(schema.required) ? schema.required : []);
    const fields = Object.entries(schema.properties || {}).map(([name, prop]) => {
        const type = normalizeOpenApiSchema(prop, ctx);
        return compact({
            name,
            wireName: name,
            wireNameSource: 'openapi-schema',
            type,
            required: required.has(name),
            requiredSource: 'openapi-schema',
            nullable: type.nullable === true,
            doc: prop?.description,
        });
    });
    return compact({
        kind: 'object',
        openApiSchemas: componentName ? [componentName] : [],
        doc: schema.description,
        fields,
    });
}

function buildEdgeComponent(ctx, name) {
    if (ctx.componentIds.has(name)) return ctx.componentIds.get(name);
    if (ctx.building.has(name)) return null;
    const schema = ctx.components[name];
    if (!schema) return null;

    ctx.building.add(name);
    let id = null;
    try {
        if (openapiComponentKind(schema) === 'enum') {
            id = normalizeOpenApiSchema(schema, ctx, name).ref ?? null;
        } else if (schema.type === 'object' || schema.properties) {
            id = internObject(ctx.reg, openapiObjectRecord(schema, ctx, name), 'edgeRpc');
        } else {
            id = normalizeOpenApiSchema(schema, ctx, name).ref ?? null;
        }
    } finally {
        ctx.building.delete(name);
    }
    if (id) ctx.componentIds.set(name, id);
    return id;
}

function inferGatewayPath(edgeDoc) {
    const paths = edgeDoc.paths || {};
    const direct = Object.keys(paths).filter(p => {
        const schema = paths[p]?.post?.requestBody?.content?.['application/json']?.schema;
        return schema?.$ref?.endsWith('/EdgeRpcRequest');
    });
    if (direct.length) return direct.sort((a, b) => a.length - b.length || a.localeCompare(b))[0];
    return Object.keys(paths).sort((a, b) => a.length - b.length || a.localeCompare(b))[0] || '/rpc';
}

function edgeResponseEnvelopeId(edgeDoc, ctx, gatewayPath) {
    const ref = edgeDoc.paths?.[gatewayPath]?.post?.responses?.['200']?.content?.['application/json']?.schema?.$ref;
    const name = resolveRef(ref);
    return name ? buildEdgeComponent(ctx, name) : null;
}

function edgeExample(media) {
    if (!includeExamples || !media) return undefined;
    if (media.example) return media.example;
    const examples = media.examples && Object.values(media.examples);
    return examples?.[0]?.value;
}

function projectEdge(edgeDoc, reg) {
    if (!edgeDoc || !Array.isArray(edgeDoc['x-edge-methods'])) {
        console.error('edge input is not a PubSoft Edge OpenAPI document (missing "x-edge-methods")');
        process.exit(1);
    }
    const ctx = createEdgeContext(edgeDoc, reg);
    const gatewayPath = inferGatewayPath(edgeDoc);
    const ops = [];
    for (const m of edgeDoc['x-edge-methods']) {
        const method = m.method;
        const pseudo = `${gatewayPath.replace(/\/$/, '')}/${method}`;
        const pseudoMedia = edgeDoc.paths?.[pseudo]?.post?.requestBody?.content?.['application/json'];
        ops.push(compact({
            id: `edge.${method}`,
            kind: 'edgeRpc',
            edge: {
                method,
                gatewayPath,
                pseudoPath: edgeDoc.paths?.[pseudo] ? pseudo : null,
            },
            transport: {
                method: 'POST',
                path: gatewayPath,
                envelope: 'EdgeRpcRequest',
            },
            summary: m.description,
            auth: {
                schemes: Array.isArray(m.schemes) ? [...m.schemes] : [],
                source: 'edge-handler-metadata',
                confidence: 'fact',
                extension: 'x-edge-auth',
            },
            input: {
                params: normalizeOpenApiSchema(m.params || {}, ctx),
            },
            output: {
                kind: 'edgeEnvelope',
                envelopeRef: edgeResponseEnvelopeId(edgeDoc, ctx, gatewayPath) ?? undefined,
                data: 'unknown',
            },
            example: edgeExample(pseudoMedia),
        }));
    }
    return ops;
}

// ---- equivalence hints ---------------------------------------------------------------
function equivalenceKey(id, type) {
    const fieldKey = f => ({
        wireName: f.wireName ?? f.name,
        required: f.required === true,
        nullable: f.nullable === true,
        type: semanticKeyType(f.type),
    });
    if (type.kind === 'enum') {
        return stableStringify({ kind: 'enum', values: type.values || [], wire: type.wire || 'unknown' });
    }
    if (type.kind !== 'object') return null;
    return stableStringify({
        kind: 'object',
        fields: (type.fields || []).map(fieldKey).sort((a, b) => String(a.wireName).localeCompare(String(b.wireName))),
    });
}

function typeEquivalences(types) {
    const groups = new Map();
    for (const [id, type] of Object.entries(types)) {
        const key = equivalenceKey(id, type);
        if (!key) continue;
        if (!groups.has(key)) groups.set(key, []);
        groups.get(key).push(id);
    }
    const result = [];
    for (const ids of groups.values()) {
        const distinct = ids.sort();
        if (distinct.length < 2) continue;
        for (let i = 0; i < distinct.length - 1; i++) {
            result.push({
                left: distinct[i],
                right: distinct[i + 1],
                confidence: 'inferred-structural',
                evidence: ['same normalized field names/types/nullability/required shape'],
            });
        }
    }
    return result;
}

// ---- UI projection -------------------------------------------------------------------
function derefType(desc, types) {
    return desc?.ref ? types[desc.ref] : null;
}

function typeLabel(desc, types) {
    if (!desc) return 'unknown';
    let label;
    if (desc.ref) {
        const target = types[desc.ref];
        label = target?.kind === 'enum'
            ? `enum(${(target.values || []).join(',')})`
            : `${desc.kind}:${desc.ref}`;
    } else if (desc.kind === 'array') {
        label = `${typeLabel(desc.element, types)}[]`;
    } else if (desc.kind === 'dictionary') {
        label = `dictionary<string,${typeLabel(desc.element, types)}>`;
    } else {
        label = desc.format ? `${desc.kind}/${desc.format}` : desc.kind || 'unknown';
    }
    return desc.truncated ? `${label}(truncated:${desc.truncatedReason || 'yes'})` : label;
}

function meaningfulSegments(path) {
    return pathParts(path);
}

function classifyHttpOperation(op) {
    const method = op.http.method.toUpperCase();
    const parts = meaningfulSegments(op.http.path).map(s => s.toLowerCase());
    const last = parts[parts.length - 1] || '';
    const hasPathParam = /\{[^}]+\}/.test(op.http.path);
    if (method === 'GET' && (['list', 'search', 'query'].includes(last) || !hasPathParam)) return 'list';
    if (method === 'GET') return 'detail';
    if (method === 'POST' && !hasPathParam && !['search', 'list', 'query'].includes(last)) return 'create';
    if (method === 'PUT' || method === 'PATCH') return 'update';
    if (method === 'DELETE') return 'delete';
    return 'actions';
}

function queryFilters(op, types) {
    const filters = [];
    for (const p of op.input?.parameters || []) {
        if (!['query', 'modelbinding'].includes(String(p.in || '').toLowerCase())) continue;
        const target = derefType(p.type, types);
        if (p.type?.kind === 'object' && target?.kind === 'object') {
            for (const f of target.fields || []) {
                filters.push(compact({
                    field: f.wireName ?? f.name,
                    type: typeLabel(f.type, types),
                    required: f.required === true,
                    sourceParameter: p.wireName ?? p.name,
                    confidence: 'inferred-query-object-shape',
                }));
            }
        } else {
            filters.push(compact({
                field: p.wireName ?? p.name,
                type: typeLabel(p.type, types),
                required: p.required === true,
                confidence: 'endpoint-metadata',
            }));
        }
    }
    return filters;
}

function objectColumns(objectType, types, confidence) {
    return (objectType?.fields || [])
        .filter(f => !['object', 'array', 'dictionary'].includes(f.type?.kind))
        .map(f => compact({
            field: f.wireName ?? f.name,
            type: typeLabel(f.type, types),
            confidence,
        }));
}

function parentScalarField(desc, types, names) {
    const obj = derefType(desc, types);
    if (obj?.kind !== 'object') return null;
    const wanted = new Set(names.map(x => x.toLowerCase()));
    const field = (obj.fields || []).find(f =>
        wanted.has(String(f.wireName ?? f.name).toLowerCase())
        && !['object', 'array', 'dictionary'].includes(f.type?.kind));
    return field ? field.wireName ?? field.name : null;
}

function inferColumns(desc, types) {
    if (!desc) return [];
    if (desc.kind === 'array') {
        return objectColumns(derefType(desc.element, types), types, 'inferred-output-array-shape');
    }
    if (desc.kind === 'object') {
        const obj = derefType(desc, types);
        const arrayField = (obj?.fields || []).find(f =>
            f.type?.kind === 'array' && derefType(f.type.element, types)?.kind === 'object'
            && ['items', 'records', 'rows', 'results', 'data', 'list'].includes(String(f.wireName ?? f.name).toLowerCase()))
            || (obj?.fields || []).find(f => f.type?.kind === 'array' && derefType(f.type.element, types)?.kind === 'object');
        if (arrayField) return objectColumns(derefType(arrayField.type.element, types), types, 'inferred-paged-output-shape');
        return objectColumns(obj, types, 'inferred-output-shape');
    }
    return [];
}

function formFields(desc, types) {
    const obj = derefType(desc, types);
    if (obj?.kind !== 'object') return [];
    return (obj.fields || []).map(f => compact({
        field: f.wireName ?? f.name,
        type: typeLabel(f.type, types),
        required: f.required === true,
        nullable: f.nullable === true,
        doc: f.doc,
    }));
}

function bodyDescriptor(op) {
    return (op.input?.parameters || []).find(p => String(p.in).toLowerCase() === 'body')?.type;
}

function inferRelations(fields) {
    return (fields || [])
        .filter(f => /(^|[a-z])Id$/.test(f.field || ''))
        .map(f => ({
            field: f.field,
            target: `${(f.field || '').replace(/Id$/, '').toLowerCase()}s`,
            confidence: 'low',
            evidence: ['field name ends in Id; target resource is a naming inference only'],
        }));
}

function projectUi(facts) {
    const types = facts.types;
    const resources = new Map();
    const ensure = key => {
        if (!resources.has(key.id)) resources.set(key.id, key);
        return resources.get(key.id);
    };

    for (const op of facts.operations) {
        if (op.kind === 'http') {
            const first = meaningfulSegments(op.http.path)[0]?.toLowerCase() || 'misc';
            const res = ensure({
                id: `http:${first}`,
                channel: 'http',
                displayName: null,
                inference: {
                    kind: 'route-shape',
                    confidence: first === 'misc' ? 'low' : 'medium',
                    evidence: [],
                },
                operations: { list: null, create: null, detail: null, update: null, delete: null, actions: [] },
                listView: null,
                forms: [],
                relations: [],
                stateMachine: null,
            });
            res.inference.evidence.push(op.id);
            const cls = classifyHttpOperation(op);
            if (cls === 'actions') res.operations.actions.push(op.id);
            else if (!res.operations[cls]) res.operations[cls] = op.id;
            if (cls === 'list' && res.operations.list === op.id) {
                const filters = queryFilters(op, types);
                const columns = inferColumns(op.output?.type, types);
                res.listView = compact({
                    endpoint: op.id,
                    filters,
                    columns,
                    pagination: {
                        style: 'unknown',
                        pageIndex: filters.find(f => /^(pageIndex|page|pageNumber)$/i.test(f.field))?.field ?? null,
                        pageSize: filters.find(f => /^(pageSize|size|limit)$/i.test(f.field))?.field ?? null,
                        total: parentScalarField(op.output?.type, types, ['total', 'totalCount', 'count']),
                    },
                });
                res.relations = uniqueObjects([...res.relations, ...inferRelations(filters)]);
            }
            if (['create', 'update', 'actions'].includes(cls)) {
                const fields = formFields(bodyDescriptor(op), types);
                if (fields.length) {
                    res.forms.push({ operation: op.id, fields });
                    res.relations = uniqueObjects([...res.relations, ...inferRelations(fields)]);
                }
            }
        } else if (op.kind === 'edgeRpc') {
            const first = op.edge.method.split('.')[0] || 'edge';
            const res = ensure({
                id: `edgeRpc:${first}`,
                channel: 'edgeRpc',
                displayName: null,
                inference: {
                    kind: 'edge-method-prefix',
                    confidence: 'medium',
                    evidence: [],
                },
                operations: { list: null, create: null, detail: null, update: null, delete: null, actions: [] },
                listView: null,
                forms: [],
                relations: [],
                stateMachine: null,
            });
            res.inference.evidence.push(op.id);
            res.operations.actions.push(op.id);
            const fields = formFields(op.input?.params, types);
            if (fields.length) {
                res.forms.push({ operation: op.id, fields });
                res.relations = uniqueObjects([...res.relations, ...inferRelations(fields)]);
            }
        }
    }

    for (const res of resources.values()) {
        res.inference.evidence = unique(res.inference.evidence);
        res.operations.actions = res.operations.actions.sort();
        res.forms.sort((a, b) => a.operation.localeCompare(b.operation));
    }
    return {
        format: 'pubsoft-ui-handoff',
        formatVersion: 1,
        sourceFacts: { sha256: sha256(stableStringify(facts)) },
        resources: [...resources.values()].sort((a, b) => a.id.localeCompare(b.id)),
        explicitUnknowns: [
            'display names and localized labels',
            'role and permission semantics',
            'state transitions',
            'relationship targets beyond low-confidence *Id naming hints',
            'Edge RPC response data payload shapes',
        ],
    };
}

function uniqueObjects(xs) {
    const seen = new Set();
    const out = [];
    for (const x of xs) {
        const key = stableStringify(x);
        if (seen.has(key)) continue;
        seen.add(key);
        out.push(x);
    }
    return out;
}

// ---- markdown projection ---------------------------------------------------------------
const md = value => String(value ?? '').replace(/\|/g, '\\|').replace(/\n/g, ' ');

function operationLabel(op) {
    if (op.kind === 'http') return `${op.http.method} ${op.http.path}`;
    if (op.kind === 'edgeRpc') return `edge-rpc ${op.edge.method} via POST ${op.edge.gatewayPath}`;
    return `${op.http?.method ?? 'NONHTTP'} ${op.http?.path ?? ''}`;
}

function emitMarkdown(facts, ui) {
    const lines = [
        '# API Handoff',
        '',
        `Source facts: pubsoft-api-facts v${facts.formatVersion}, sha256 ${sha256(stableStringify(facts))}`,
        '',
        'Unknown means unknown. Do not invent missing fields, labels, transitions, permissions, relationships, or response payload shapes.',
        '`wireNameSource=inferred-aspnet-camelcase` is probable, not guaranteed. `auth.label` for HTTP endpoints is a catalog label, not proof of the enforcing authentication or permission scheme. HTTP `requiredSource=catalog-metadata` is catalog/model metadata, not proof that the serializer rejects an absent JSON key. Edge RPC `output.data` is unconstrained.',
        '',
        '## Sources',
    ];
    for (const s of facts.sources) lines.push(`- ${s.kind}: ${s.input} (sha256 ${s.sha256})`);
    lines.push('', '## Resources');
    for (const res of ui.resources) {
        lines.push('', `### ${res.id} — inferred, confidence ${res.inference.confidence}`);
        lines.push(`Evidence: ${res.inference.evidence.map(x => `\`${x}\``).join(', ')}`);
        const opIds = [
            ['list', res.operations.list],
            ['create', res.operations.create],
            ['detail', res.operations.detail],
            ['update', res.operations.update],
            ['delete', res.operations.delete],
        ].filter(([, id]) => id);
        if (opIds.length) {
            lines.push('', 'Operations:');
            for (const [kind, id] of opIds) {
                const op = facts.operations.find(o => o.id === id);
                lines.push(`- ${kind}: \`${operationLabel(op)}\`${op?.summary ? ` — ${md(op.summary)}` : ''}`);
            }
        }
        if (res.operations.actions.length) {
            lines.push('', 'Actions:');
            for (const id of res.operations.actions) {
                const op = facts.operations.find(o => o.id === id);
                lines.push(`- \`${operationLabel(op)}\`${op?.summary ? ` — ${md(op.summary)}` : ''}`);
            }
        }
        if (res.listView?.filters?.length) {
            lines.push('', 'List filters:', '', '| field | type | required | confidence |', '|---|---|---:|---|');
            for (const f of res.listView.filters)
                lines.push(`| ${md(f.field)} | ${md(f.type)} | ${f.required ? 'yes' : 'no'} | ${md(f.confidence)} |`);
        }
        if (res.listView?.columns?.length) {
            lines.push('', 'Columns:', '', '| field | type | confidence |', '|---|---|---|');
            for (const c of res.listView.columns)
                lines.push(`| ${md(c.field)} | ${md(c.type)} | ${md(c.confidence)} |`);
        }
        if (res.forms.length) {
            lines.push('', 'Forms:');
            for (const form of res.forms) {
                lines.push(`- ${form.operation}:`);
                for (const f of form.fields)
                    lines.push(`  - \`${md(f.field)}\` ${md(f.type)}${f.required ? ' required' : ''}${f.nullable ? ' nullable' : ''}`);
            }
        }
        if (res.relations.length) {
            lines.push('', 'Low-confidence relation hints:');
            for (const r of res.relations) lines.push(`- \`${md(r.field)}\` → \`${md(r.target)}\` (${md(r.evidence.join('; '))})`);
        }
    }
    const projected = new Set();
    for (const res of ui.resources) {
        for (const id of [res.operations.list, res.operations.create, res.operations.detail,
            res.operations.update, res.operations.delete, ...res.operations.actions])
            if (id) projected.add(id);
        for (const form of res.forms) projected.add(form.operation);
    }
    const unprojected = facts.operations.filter(op => !projected.has(op.id));
    if (unprojected.length) {
        lines.push('', '## Operations outside the inferred resource projection',
            'These are API facts that the projection did not safely classify. Their absence from inferred lists/forms is not proof that they are unimportant.');
        for (const op of unprojected)
            lines.push(`- \`${operationLabel(op)}\` (id \`${op.id}\`, kind \`${op.kind}\`)${op.summary ? ` — ${md(op.summary)}` : ''}`);
    }
    lines.push('', '## Explicit unknowns');
    for (const x of ui.explicitUnknowns) lines.push(`- ${x}`);
    return lines.join('\n') + '\n';
}

// ---- load, project, write ---------------------------------------------------------------
const reg = createRegistry();
const sources = [];
let operations = [];

if (catalogSrc) {
    const catalog = await loadJson(catalogSrc, 'catalog');
    operations.push(...projectCatalog(catalog, reg));
    sources.push(compact({
        kind: 'pubsoft-docs-catalog',
        input: catalogSrc,
        sha256: sha256(stableStringify(catalog)),
        title: catalog.title,
    }));
}
if (edgeSrc) {
    const edgeDoc = await loadJson(edgeSrc, 'edge-openapi');
    operations.push(...projectEdge(edgeDoc, reg));
    sources.push(compact({
        kind: 'edge-openapi',
        input: edgeSrc,
        sha256: sha256(stableStringify(edgeDoc)),
        title: edgeDoc.info?.title,
        openApi: edgeDoc.openapi,
    }));
}

operations = makeOperationIds(operations).sort((a, b) => a.id.localeCompare(b.id));
const facts = {
    format: 'pubsoft-api-facts',
    formatVersion: 1,
    service: { title: sources.map(s => s.title).find(Boolean) ?? null },
    sources,
    types: sortObjectByKey(reg.types),
    operations,
    typeEquivalences: [],
    explicitUnknowns: [
        'HTTP catalog auth labels do not identify the enforcing authentication scheme or business permission semantics.',
        'HTTP CLR property wire names are inferred unless wireNameSource=attribute.',
        'HTTP required markers from catalog metadata do not prove serializer-level rejection of absent JSON keys.',
        'Edge RPC response data payload shapes are unconstrained.',
        'Display names, role semantics, state transitions, and authoritative relationships are not API surface facts.',
    ],
};
facts.typeEquivalences = typeEquivalences(facts.types);

const ui = projectUi(facts);
const markdown = emitMarkdown(facts, ui);

mkdirSync(outDir, { recursive: true });
writeFileSync(join(outDir, 'api-facts.json'), JSON.stringify(facts, null, 2) + '\n');
writeFileSync(join(outDir, 'ui-handoff.json'), JSON.stringify(ui, null, 2) + '\n');
writeFileSync(join(outDir, 'api-handoff.md'), markdown);
console.log(`wrote ${join(outDir, 'api-facts.json')}, ui-handoff.json, api-handoff.md: ` +
    `${operations.length} operations, ${Object.keys(facts.types).length} types, ${ui.resources.length} resources`);
