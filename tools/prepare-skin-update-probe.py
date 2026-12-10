"""Prepare an isolated read-only probe using the existing Windows message bridge.

The diagnostic dispatch has no skin/camera write commands. Separate protocol,
message and mapping names avoid resident production DLLs consuming requests.

The rewrites below are anchored with regexes and asserted, because hand-formatted
constants drift: a silently unmatched rewrite leaves the probe on the production
protocol and every capture is rejected as `probe_stopped:invalid_reply`.
"""
from pathlib import Path
import argparse
import re, shutil

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--effects', action='store_true', help='Build a read-only skin resource cache probe instead of the executable-code probe')
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
source = root / 'native/LeagueSkinCore'
dest = root / ('.artifacts/skin-effects-probe' if args.effects else 'tmp/skin-update-probe')
native = dest / 'native'
native.mkdir(parents=True, exist_ok=True)
for path in (source / 'native').glob('*.h'):
    shutil.copy2(path, native / path.name)
shutil.copy2(source / 'build.ps1', dest / 'build.ps1')
code = (source / 'native/core.cpp').read_text(encoding='utf-8-sig')
protocol = 4 if args.effects else 3
message = '538' if args.effects else '539'
namespace = 'LeagueSkinEffectsProbe.v4.' if args.effects else 'LeagueSkinUpdateProbe.v3.'

def rewrite(pattern, replacement, text, label):
    updated, count = re.subn(pattern, replacement, text)
    assert count == 1, f'{label}: expected exactly one rewrite, matched {count}'
    return updated

code = rewrite(r'\bProtocol\s*=\s*2\b', f'Protocol = {protocol}', code, 'protocol constant')
code = rewrite(r'\bBridgeMessage\s*=\s*WM_APP\s*\+\s*0x[0-9a-fA-F]+\b',
               f'BridgeMessage = WM_APP + 0x{message}', code, 'bridge message')
updated = code.replace('LeagueSkinCore.v2.', namespace).replace('LeagueSkinCore.Auto.v1.', namespace)
assert updated != code, 'probe namespace: no LeagueSkinCore namespace found'
code = updated
code = code.replace('#include "standalone_core.h"', '#include "standalone_core.h"\n#include "update_probe.h"')
assert 'static void process(Request* r) { independentProcess(r); }' in code, 'dispatch anchor moved'
code = code.replace('static void process(Request* r) { independentProcess(r); }',
                    'static void process(Request* r) { updateProbe(r); }')
# Only the probe's own read-only commands may be claimed, so a resident build of the
# production core can never answer with a skin-applying branch.
commands = '(r->command==6)' if args.effects else '(r->command==6 || r->command==10)'
code = rewrite(r'\(r->command\s*>=\s*6\s*&&\s*r->command\s*<=\s*\d+\)', commands, code, 'command gate')
(native / 'core.cpp').write_text(code, encoding='utf-8')
shutil.copy2(root / ('tools/skin-effects-probe.h' if args.effects else 'tools/skin-update-probe.h'), native / 'update_probe.h')
print(dest)
