#!/usr/bin/env bash
# Union coverage gate — single implementation shared by CI and the local release
# gate so a coverage failure can never be CI-only. Tracks line and branch coverage,
# plus a floor for security-critical packages.
set -euo pipefail
cd "$(dirname "$0")/.."

python3 - <<'PY'
import glob
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

LINE_FLOOR = 70.0
BRANCH_FLOOR = 60.0
CRITICAL_PACKAGE_LINE_FLOOR = 65.0


def source_path(filename):
    normalized = filename.replace('\\', '/')
    marker = '/src/'
    if marker in normalized:
        return normalized[normalized.rindex(marker) + 1:]
    if normalized.startswith('src/'):
        return normalized
    return None


def package_name(path):
    parts = path.split('/')
    return parts[2] if len(parts) > 2 else '(unknown)'


def is_security_critical(package):
    return (
        package.startswith('PubSoft.Security')
        or package.startswith('PubSoft.Authentication')
        or package in {
            'PubSoft.AspNetCore',
            'PubSoft.Authorization',
            'PubSoft.Cryptography',
            'PubSoft.Edge',
            'PubSoft.Edge.Core',
            'PubSoft.Logging',
            'PubSoft.Messaging.Outbox',
            'PubSoft.Tokens',
        }
    )


line_hits = {}
# Cobertura does not identify individual branch outcomes, but it does split a
# line into jump/switch conditions. Keep the maximum covered outcome count for
# each condition independently so complementary coverage from different test
# projects is not hidden by the line-level aggregate. Because outcome identity
# is unavailable, equal percentages still union conservatively (50% + 50% is
# treated as the same outcome, not automatically as 100%).
branch_conditions = {}

for report in glob.glob('coverage-results/*.cobertura.xml'):
    for cls in ET.parse(report).getroot().iter('class'):
        path = source_path(cls.get('filename', ''))
        if (
            path is None
            or 'PubSoft.' not in path
            or '/tests/' in path
            or '/obj/' in path
            or path.endswith('.g.cs')
            or path.endswith('.AssemblyInfo.cs')
        ):
            continue

        for line in cls.iter('line'):
            number = line.get('number')
            if number is None:
                continue
            line_key = (path, int(number))
            line_hits[line_key] = max(line_hits.get(line_key, 0), int(line.get('hits', 0)))

            if line.get('branch', '').lower() != 'true':
                continue
            match = re.search(r'\((\d+)/(\d+)\)', line.get('condition-coverage', ''))
            if not match:
                continue
            aggregate_covered, aggregate_total = int(match.group(1)), int(match.group(2))
            line_number = int(number)
            conditions_element = line.find('conditions')
            conditions = list(conditions_element) if conditions_element is not None else []

            if not conditions:
                key = (path, line_number, -1)
                previous_covered, previous_total = branch_conditions.get(key, (0, 0))
                branch_conditions[key] = (max(previous_covered, aggregate_covered), max(previous_total, aggregate_total))
                continue

            jump_count = sum(1 for condition in conditions if condition.get('type') == 'jump')
            switch_count = sum(1 for condition in conditions if condition.get('type') == 'switch')
            # Jump conditions have exactly two outcomes. A switch consumes the
            # remaining outcomes in the line aggregate; when malformed input is
            # encountered, inflate the denominator rather than overstate coverage.
            switch_outcome_total = max(aggregate_total - (2 * jump_count), 2 * switch_count)
            switch_base, switch_extra = divmod(switch_outcome_total, switch_count) if switch_count else (0, 0)
            switch_index = 0

            for condition in conditions:
                condition_type = condition.get('type')
                if condition_type == 'jump':
                    outcome_total = 2
                elif condition_type == 'switch':
                    outcome_total = switch_base + (1 if switch_index < switch_extra else 0)
                    switch_index += 1
                else:
                    outcome_total = 2

                try:
                    condition_percent = float(condition.get('coverage', '0').rstrip('%'))
                except ValueError:
                    condition_percent = 0.0
                covered = int((condition_percent * outcome_total / 100.0) + 0.5)
                covered = max(0, min(outcome_total, covered))
                condition_number = int(condition.get('number', '-1'))
                key = (path, line_number, condition_number)
                previous_covered, previous_total = branch_conditions.get(key, (0, 0))
                branch_conditions[key] = (max(previous_covered, covered), max(previous_total, outcome_total))

line_total = len(line_hits)
line_covered = sum(1 for hits in line_hits.values() if hits > 0)
branch_total = sum(total for _, total in branch_conditions.values())
branch_covered = sum(covered for covered, _ in branch_conditions.values())
line_pct = line_covered * 100 / max(line_total, 1)
branch_pct = branch_covered * 100 / max(branch_total, 1)

print(f'UNION line coverage: {line_covered}/{line_total} = {line_pct:.1f}% (floor {LINE_FLOOR:.0f}%)')
print(f'UNION branch coverage: {branch_covered}/{branch_total} = {branch_pct:.1f}% (floor {BRANCH_FLOOR:.0f}%)')

package_lines = defaultdict(lambda: [0, 0])
for (path, _), hits in line_hits.items():
    package = package_name(path)
    package_lines[package][1] += 1
    if hits > 0:
        package_lines[package][0] += 1

failures = []
if line_pct < LINE_FLOOR:
    failures.append(f'global line coverage {line_pct:.1f}% is below {LINE_FLOOR:.0f}%')
if branch_pct < BRANCH_FLOOR:
    failures.append(f'global branch coverage {branch_pct:.1f}% is below {BRANCH_FLOOR:.0f}%')

critical = sorted(package for package in package_lines if is_security_critical(package))
print('security-critical package line floors:')
for package in critical:
    covered, total = package_lines[package]
    pct = covered * 100 / max(total, 1)
    status = 'ok' if pct >= CRITICAL_PACKAGE_LINE_FLOOR else 'FAIL'
    print(f'  {package}: {covered}/{total} = {pct:.1f}% (floor {CRITICAL_PACKAGE_LINE_FLOOR:.0f}%) [{status}]')
    if pct < CRITICAL_PACKAGE_LINE_FLOOR:
        failures.append(f'{package} line coverage {pct:.1f}% is below {CRITICAL_PACKAGE_LINE_FLOOR:.0f}%')

if failures:
    for failure in failures:
        print(f'COVERAGE GATE FAILURE: {failure}', file=sys.stderr)
    sys.exit(1)
PY
