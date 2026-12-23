---
purpose: local configuration guide for org-private forbidden-identifier scanning
audience: contributors and maintainers running pre-push verification
owner: PubSoft maintainers
last-reviewed: 2026-12-10
---

# Internal identifier scanning

**English** | [简体中文](internal-identifier-scanning.zh-CN.md)

PubSoft scans public source for organization-private identifiers with two layers:

- the compile-time `PUBSOFT002` analyzer over source and additional files;
- `scripts/check-internal-identifiers.sh` over tracked files.

`PUBSOFT002` findings are deliberately not suppressible with `pubsoft:exempt`: a match must be removed or neutralized because this compliance gate fails closed. Other analyzer families may keep documented per-line exemptions, but they do not apply to forbidden-identifier scanning.

The actual token list is intentionally **not committed**. It is injected in CI from
`PUBSOFT_FORBIDDEN_PATTERNS` and `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS`.
Both values are regular expressions; use `|` alternation for multiple tokens. Prefer
escaped literals plus simple alternation because the shell gate uses POSIX ERE while the
analyzer uses .NET regex; avoid engine-specific lookahead or backreferences.

| Variable | Scope |
|---|---|
| `PUBSOFT_FORBIDDEN_PATTERNS` | every scanned/tracked file |
| `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS` | tracked files outside `tests/`; use it for values that tests legitimately need as fixtures |

## Local setup

1. Copy the sanitized shape if useful:

   ```bash
   cp docs/examples/pubsoft-forbidden-patterns.env.example .env.pubsoft-scan
   ```

   `.env.pubsoft-scan` is covered by the git-ignored `.env.*` pattern; the scanner script itself
   is committed and contains no private tokens. Replace the example values with the org-private list
   from the approved secret store. Do not paste real identifiers into the repository,
   issues, chat logs, or shell history shared with others.

2. Load the file in the shell before verification:

   ```bash
   set -a
   . ./.env.pubsoft-scan
   set +a
   bash scripts/check-internal-identifiers.sh
   bash scripts/verify-before-push.sh
   ```

3. For a one-off run, inject the values inline instead:

   ```bash
   PUBSOFT_FORBIDDEN_PATTERNS='example-internal\.test|ExampleOrg' \
   PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS='10\.10\.99\.99' \
   bash scripts/check-internal-identifiers.sh
   ```

The shell script is committed because it is pattern-free; only the private regex values remain
outside the repository. Unset variables intentionally make the scan a no-op in public forks or
unconfigured local environments; the organization CI remains authoritative because it injects the
approved list. Invalid shell regexes fail closed rather than silently skipping the scan.
If an internal identifier is unavoidable in a test fixture, prefer neutral values first.
Use `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS` only when the fixture genuinely needs
a realistic shape. Use the narrowest possible regex and escape regex metacharacters.
