#!/usr/bin/env bash
# Offline fixture gate for scripts/apigen.mjs and scripts/apihandoff.mjs — validates
# deterministic output, wire-parameter projection, UI inference evidence, and --no-examples redaction.
set -euo pipefail
cd "$(dirname "$0")/.."

if ! command -v node >/dev/null 2>&1; then
  echo "node is required to verify apihandoff.mjs" >&2
  exit 1
fi

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

cat > "$tmp/catalog.json" <<'JSON'
{
  "title": "Task API",
  "generatedAt": "2026-01-01T00:00:00Z",
  "groups": [
    {
      "name": "tasks",
      "endpoints": [
        {
          "method": "GET",
          "path": "/api/tasks/search",
          "summary": "Searches tasks.",
          "auth": "permission",
          "returns": "TaskListResult",
          "parameters": [
            {
              "name": "input",
              "at": "Query",
              "type": "TaskListInput",
              "required": true,
              "schema": {
                "kind": "object", "type": "TaskListInput", "clrType": "Acme.Tasks.TaskListInput",
                "fields": [
                  { "name": "ProjectId", "kind": "primitive", "type": "Int64", "nullable": true, "required": false, "canWrite": true },
                  { "name": "Status", "kind": "enum", "type": "TaskStatus", "clrType": "Acme.Tasks.TaskStatus", "nullable": true, "required": false, "canWrite": true, "enumValues": ["Open", "Closed"] },
                  { "name": "Keyword", "kind": "primitive", "type": "String", "nullable": true, "required": false, "canWrite": true },
                  { "name": "PageIndex", "kind": "primitive", "type": "Int32", "required": true, "canWrite": true }
                ]
              }
            },
            { "name": "ct", "at": "Special", "type": "CancellationToken", "required": false },
            { "name": "identityAppService", "at": "Services", "type": "ITaskAppService", "required": false }
          ],
          "responseSchema": {
            "kind": "object", "type": "TaskListResult", "clrType": "Acme.Tasks.TaskListResult",
            "fields": [
              { "name": "Total", "kind": "primitive", "type": "Int32", "required": true, "canWrite": true },
              { "name": "Items", "kind": "array", "type": "List<TaskRow>", "required": true, "canWrite": true,
                "element": { "kind": "object", "type": "TaskRow", "clrType": "Acme.Tasks.TaskRow", "fields": [
                  { "name": "Id", "kind": "primitive", "type": "Int64", "required": true, "canWrite": true },
                  { "name": "Title", "kind": "primitive", "type": "String", "required": true, "canWrite": true },
                  { "name": "Status", "kind": "enum", "type": "TaskStatus", "clrType": "Acme.Tasks.TaskStatus", "required": true, "canWrite": true, "enumValues": ["Open", "Closed"] }
                ] } },
              { "name": "First", "kind": "object", "type": "TaskRowSnapshot", "clrType": "Acme.Tasks.TaskRowSnapshot", "required": false, "canWrite": true,
                "fields": [
                  { "name": "Id", "kind": "primitive", "type": "Int64", "required": true, "canWrite": true },
                  { "name": "Title", "kind": "primitive", "type": "String", "required": true, "canWrite": true },
                  { "name": "Status", "kind": "enum", "type": "TaskStatus", "clrType": "Acme.Tasks.TaskStatus", "required": true, "canWrite": true, "enumValues": ["Open", "Closed"] }
                ] }
            ]
          },
          "example": { "total": 1, "items": [ { "id": 1, "title": "demo", "status": "open" } ] }
        },
        {
          "method": "WS",
          "path": "/ws/tasks",
          "summary": "Task change notifications.",
          "auth": "unknown",
          "parameters": []
        },
        {
          "method": "GET",
          "path": "/api/tasks/search-detailed",
          "summary": "Searches tasks with a detailed projection.",
          "auth": "permission",
          "returns": "TaskListResult",
          "parameters": []
        },
        {
          "method": "GET",
          "path": "/api/tasks/{id:long}",
          "summary": "Gets a task.",
          "auth": "permission",
          "returns": "TaskRow",
          "parameters": [
            { "name": "id", "at": "Path", "type": "Int64", "required": true },
            { "name": "ct", "at": "Special", "type": "CancellationToken", "required": false }
          ]
        },
        {
          "method": "POST",
          "path": "/api/tasks",
          "summary": "Creates a task.",
          "auth": "unknown",
          "parameters": [
            { "name": "body", "at": "Body", "type": "CreateTaskInput", "required": true,
              "schema": { "kind": "object", "type": "CreateTaskInput", "clrType": "Acme.Tasks.CreateTaskInput", "fields": [
                { "name": "ProjectId", "kind": "primitive", "type": "Int64", "required": true, "canWrite": true },
                { "name": "Title", "kind": "primitive", "type": "String", "required": true, "canWrite": true }
              ] } }
          ]
        }
      ]
    }
  ]
}
JSON

cat > "$tmp/edge.json" <<'JSON'
{
  "openapi": "3.0.3",
  "info": { "title": "Edge RPC", "version": "1.0.0" },
  "paths": {
    "/rpc": {
      "post": {
        "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/EdgeRpcRequest" } } } },
        "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/EdgeRpcResponse" } } } } }
      }
    },
    "/rpc/task.close": { "post": { "requestBody": { "content": { "application/json": { "example": { "clientId": "demo-app" } } } } } }
  },
  "components": { "schemas": {
    "EdgeRpcRequest": { "type": "object", "properties": { "clientId": { "type": "string" }, "method": { "type": "string" } }, "required": ["clientId", "method"] },
    "EdgeRpcResponse": { "type": "object", "properties": { "ok": { "type": "boolean" }, "code": { "type": "string" }, "data": {} }, "required": ["ok", "code", "data"] },
    "CloseTaskParams": { "type": "object", "properties": {
      "taskId": { "type": "integer", "format": "int64" },
      "reason": { "type": "string", "nullable": true },
      "mode": { "type": "string", "enum": ["soft", "hard"] },
      "children": { "type": "array", "items": { "$ref": "#/components/schemas/CloseTaskParams" } }
    }, "required": ["taskId"] }
  } },
  "x-edge-methods": [
    { "method": "task.close", "schemes": ["hmac", "session"], "params": { "$ref": "#/components/schemas/CloseTaskParams" }, "description": "Closes a task." }
  ]
}
JSON

node --check scripts/apigen.mjs
node --check scripts/apihandoff.mjs
node scripts/apihandoff.mjs --catalog "$tmp/catalog.json" --edge-openapi "$tmp/edge.json" --out "$tmp/out-a" >/dev/null
node scripts/apihandoff.mjs --catalog "$tmp/catalog.json" --edge-openapi "$tmp/edge.json" --out "$tmp/out-b" >/dev/null
cmp "$tmp/out-a/api-facts.json" "$tmp/out-b/api-facts.json"
cmp "$tmp/out-a/ui-handoff.json" "$tmp/out-b/ui-handoff.json"
cmp "$tmp/out-a/api-handoff.md" "$tmp/out-b/api-handoff.md"

node scripts/apigen.mjs "$tmp/catalog.json" -o "$tmp/api-client.ts" >/dev/null
node scripts/apigen.mjs "$tmp/catalog.json" --lang cs --name Demo -o "$tmp/DemoClient.cs" >/dev/null
node - "$tmp/api-client.ts" "$tmp/DemoClient.cs" <<'NODE'
const fs = require('node:fs');
const [ts, cs] = process.argv.slice(2).map(file => fs.readFileSync(file, 'utf8'));
const assert = (condition, message) => { if (!condition) throw new Error(message); };
for (const [name, source] of [['TypeScript', ts], ['C#', cs]]) {
  assert(!/\bct\b/.test(source), `${name} client leaks CancellationToken as a wire parameter`);
  assert(!/\bidentityAppService\b/.test(source), `${name} client leaks an injected service as a wire parameter`);
}
assert(/\binput\b/.test(ts), 'TypeScript client dropped the real query parameter');
assert(ts.includes('getTasksId: (id: number)'), 'TypeScript client did not type the constrained route parameter from catalog metadata');
assert(ts.includes('`/api/tasks/${encodeURIComponent(String(id))}`'), 'TypeScript client did not strip the route constraint and encode the path parameter');
assert(!ts.includes('{id:long}'), 'TypeScript client leaks an ASP.NET route constraint into the wire path');
assert(cs.includes('GetTasksIdAsync(long id)'), 'C# client did not type the constrained route parameter from catalog metadata');
assert(!cs.includes('{id:long}'), 'C# client leaks an ASP.NET route constraint into the wire path');
const helperStart = ts.indexOf('function appendQuery');
const helperEnd = ts.indexOf('\n\nasync function req', helperStart);
assert(helperStart >= 0 && helperEnd > helperStart, 'TypeScript client does not emit recursive query serialization');
const helperSource = ts.slice(helperStart, helperEnd)
  .replace('u: URL, key: string, value: any', 'u, key, value');
const querySerializer = eval(`${helperSource}\nappendQuery`);
const entries = [];
const target = { searchParams: { append: (key, value) => entries.push([key, value]) } };
querySerializer(target, 'input', {
  ProjectId: 7,
  Status: 'Open',
  Ids: [1, 2],
  Nested: { Label: 'nested' },
  Lookup: { foo: 'bar' },
  When: new Date('2026-01-02T03:04:05.000Z'),
  Missing: null,
});
assert(JSON.stringify(entries) === JSON.stringify([
  ['input.ProjectId', '7'],
  ['input.Status', 'Open'],
  ['input.Ids[0]', '1'],
  ['input.Ids[1]', '2'],
  ['input.Nested.Label', 'nested'],
  ['input.Lookup.foo', 'bar'],
  ['input.When', '2026-01-02T03:04:05.000Z'],
]), `complex query object serialized to wrong ASP.NET model-binding keys: ${JSON.stringify(entries)}`);
NODE

node - "$tmp/catalog.json" "$tmp/catalog-untyped.json" <<'NODE'
const fs = require('node:fs');
const [input, output] = process.argv.slice(2);
const catalog = JSON.parse(fs.readFileSync(input, 'utf8'));
for (const group of catalog.groups) for (const endpoint of group.endpoints) delete endpoint.example;
fs.writeFileSync(output, JSON.stringify(catalog));
NODE
node scripts/apigen.mjs "$tmp/catalog-untyped.json" --lang cs --name DemoUntyped -o "$tmp/DemoUntypedClient.cs" >/dev/null
compile_generated_cs() {
  local source="$1" name="$2"
  local dir="$tmp/compile-$name"
  mkdir -p "$dir"
  cat > "$dir/compile.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
</Project>
EOF
  cp "$source" "$dir/"
  if ! dotnet build "$dir/compile.csproj" -c Release --nologo -v q >"$dir/build.log" 2>&1; then
    cat "$dir/build.log" >&2
    echo "generated C# client does not compile ($name)" >&2
    exit 1
  fi
}
compile_generated_cs "$tmp/DemoClient.cs" typed
compile_generated_cs "$tmp/DemoUntypedClient.cs" untyped

node - "$tmp/catalog.json" "$tmp/catalog-header.json" <<'NODE'
const fs = require('node:fs');
const [input, output] = process.argv.slice(2);
const catalog = JSON.parse(fs.readFileSync(input, 'utf8'));
catalog.groups[0].endpoints[0].parameters.push({ name: 'tenantHeader', at: 'Header', type: 'String', required: true });
fs.writeFileSync(output, JSON.stringify(catalog));
NODE
if node scripts/apigen.mjs "$tmp/catalog-header.json" -o "$tmp/header-client.ts" >"$tmp/header-client.log" 2>&1; then
  echo "apigen silently accepted an unsupported wire binding source" >&2
  exit 1
fi
if ! grep -q "unsupported parameter binding sources" "$tmp/header-client.log"; then
  echo "apigen unsupported-binding failure did not identify the problem" >&2
  exit 1
fi
node scripts/apihandoff.mjs --catalog "$tmp/catalog-header.json" --out "$tmp/out-header" >/dev/null
node - "$tmp/out-header/api-facts.json" <<'NODE'
const fs = require('node:fs');
const facts = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const list = facts.operations.find(o => o.id === 'http.get.tasks.search');
const header = list?.input?.parameters?.find(p => p.name === 'tenantHeader');
if (header?.in !== 'header') throw new Error('apihandoff must retain genuine wire binding-source facts');
if (list.input.parameters.some(p => p.name === 'ct' || p.name === 'identityAppService'))
  throw new Error('apihandoff leaks non-wire parameters');
NODE

if node scripts/apihandoff.mjs --out "$tmp/out-missing-input" >/dev/null 2>&1; then
  echo "apihandoff accepted missing inputs" >&2
  exit 1
fi
if node scripts/apihandoff.mjs --catalog "$tmp/catalog.json" --wire-naming bogus --out "$tmp/out-bad-naming" >/dev/null 2>&1; then
  echo "apihandoff accepted invalid --wire-naming" >&2
  exit 1
fi

node scripts/apihandoff.mjs --catalog "$tmp/catalog.json" --edge-openapi "$tmp/edge.json" --out "$tmp/out-no-examples" --no-examples >/dev/null
if grep -R '"example"' "$tmp/out-no-examples" >/dev/null; then
  echo "--no-examples output still contains example keys" >&2
  exit 1
fi

node - "$tmp/out-a" <<'NODE'
const fs = require('node:fs');
const path = require('node:path');
const dir = process.argv[2];
const facts = JSON.parse(fs.readFileSync(path.join(dir, 'api-facts.json'), 'utf8'));
const ui = JSON.parse(fs.readFileSync(path.join(dir, 'ui-handoff.json'), 'utf8'));
const markdown = fs.readFileSync(path.join(dir, 'api-handoff.md'), 'utf8');
const assert = (condition, message) => { if (!condition) throw new Error(message); };

assert(facts.format === 'pubsoft-api-facts' && facts.formatVersion === 1, 'facts format marker mismatch');
assert(facts.sources.length === 2, 'expected both catalog and edge sources');
assert(facts.operations.length === 6, 'expected four HTTP operations, one WS operation, and one Edge operation');
const list = facts.operations.find(o => o.id === 'http.get.tasks.search');
const edge = facts.operations.find(o => o.id === 'edge.task.close');
assert(list?.auth?.confidence === 'label-only', 'HTTP auth must remain label-only');
const listParameterNames = list.input.parameters.map(p => p.name);
assert(listParameterNames.includes('input'), 'wire query parameter missing from HTTP facts');
assert(!listParameterNames.includes('ct'), 'HTTP facts leak CancellationToken as a wire parameter');
assert(!listParameterNames.includes('identityAppService'), 'HTTP facts leak an injected service as a wire parameter');
assert(edge?.auth?.confidence === 'fact', 'Edge schemes must be facts');
assert(edge?.output?.data === 'unknown', 'Edge response data must stay unknown');
const matchingEnums = Object.values(facts.types).filter(t => t.kind === 'enum' && t.values?.join(',') === 'Open,Closed');
assert(matchingEnums.length === 1, 'shared HTTP enum structure must be deduplicated');
const rowTypes = Object.values(facts.types).filter(t => t.kind === 'object'
  && t.clrTypes?.includes('Acme.Tasks.TaskRow')
  && t.clrTypes?.includes('Acme.Tasks.TaskRowSnapshot'));
assert(rowTypes.length === 1, 'structurally identical CLR objects must be deduplicated with provenance aliases');
const closeType = Object.values(facts.types).find(t => t.kind === 'object' && t.openApiSchemas?.includes('CloseTaskParams'));
assert(closeType, 'Edge params type missing');
const children = closeType.fields.find(f => f.name === 'children');
assert(children?.type?.element?.truncatedReason === 'cycle', 'recursive Edge schema must be explicitly truncated');

const tasks = ui.resources.find(r => r.id === 'http:tasks');
assert(tasks?.operations?.list === 'http.get.tasks.search', 'tasks list operation not inferred');
assert(tasks?.listView?.endpoint === 'http.get.tasks.search', 'listView must stay aligned with the selected list operation');
for (const field of ['projectId', 'status', 'keyword', 'pageIndex'])
  assert(tasks.listView.filters.some(f => f.field === field), `missing filter ${field}`);
for (const field of ['id', 'title', 'status'])
  assert(tasks.listView.columns.some(c => c.field === field), `missing column ${field}`);
assert(tasks.inference.evidence.length >= 2, 'resource inference evidence missing');
assert(tasks.listView.pagination.total === 'total', 'parent total field not inferred');
const edgeResource = ui.resources.find(r => r.id === 'edgeRpc:task');
assert(edgeResource?.forms?.[0]?.fields?.some(f => f.field === 'taskId' && f.required), 'Edge form projection missing taskId');
assert(markdown.includes('Unknown means unknown'), 'markdown must instruct consumers not to invent unknowns');
assert(markdown.includes('opaque(truncated:cycle)[]'), 'markdown must surface recursive schema truncation');
assert(markdown.includes('Operations outside the inferred resource projection'), 'markdown must disclose unprojected operations');
assert(markdown.includes('WS /ws/tasks'), 'markdown must include the unprojected WS operation');
assert(markdown.includes('wireNameSource=inferred-aspnet-camelcase'), 'markdown must explain inferred wire names');
NODE

node scripts/apihandoff.mjs --catalog "$tmp/catalog.json" --wire-naming unknown --out "$tmp/out-unknown" >/dev/null
node - "$tmp/out-unknown" <<'NODE'
const fs = require('node:fs');
const path = require('node:path');
const facts = JSON.parse(fs.readFileSync(path.join(process.argv[2], 'api-facts.json'), 'utf8'));
const input = Object.values(facts.types).find(t => t.clrTypes?.includes('Acme.Tasks.TaskListInput'));
if (!input?.fields?.every(f => f.wireName === null && f.wireNameSource === 'unknown'))
  throw new Error('--wire-naming unknown did not produce explicit unknown wire names');
NODE

echo "apihandoff fixture gate passed"
