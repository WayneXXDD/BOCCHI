"""Verify the complete active upstream engine, all documented adaptations and old settings identity."""
import hashlib, json, re, subprocess
from pathlib import Path
root=Path(__file__).resolve().parents[2]
manifest=json.loads((root/'vendor/bocchi-4.3.0.0/port.json').read_text(encoding='utf-8'))
navigation=json.loads((root/'vendor/bocchi-4.3.0.0/navigation-adaptations.json').read_text(encoding='utf-8'))
assert set(navigation) <= {entry['path'] for entry in manifest['preserved']+manifest['compatibleExtensions']}

# Undo only complete, uniquely anchored provider changes. Any other change still
# fails the original blob hash or the full source comparison, even in these files.
def before_navigation(path, text):
    for patch in reversed(navigation.get(path, [])):
        before, after = patch['before'], patch['after']
        assert before and after and before != after and text.count(after) == 1, f"Missing or ambiguous navigation change: {path}"
        assert text.count('\n', 0, text.index(after)) + 1 == patch['line'], f"Misplaced navigation change: {path}"
        text = text.replace(after, before, 1)
    return text

def blob(path):
    data=subprocess.check_output(['git','show','HEAD:'+path], cwd=root)
    if path in navigation:
        data=before_navigation(path, data.decode('utf-8')).encode('utf-8')
    return hashlib.sha1(b'blob '+str(len(data)).encode()+b'\0'+data).hexdigest()
for entry in manifest['files']+manifest['preserved']:
    assert blob(entry['path'])==entry['gitBlob'], f"Source/config identity changed: {entry['path']}"
for entry in manifest.get('compatibleExtensions', []):
    original=entry['original']
    data=original.encode('utf-8')
    assert hashlib.sha1(b'blob '+str(len(data)).encode()+b'\0'+data).hexdigest()==entry['originalGitBlob']
    expected=original.rstrip()[:-1]+entry['appendBeforeFinalBrace']+'}\n'
    actual=(root/entry['path']).read_text(encoding='utf-8')
    assert expected==before_navigation(entry['path'], actual), f"Existing settings changed: {entry['path']}"
prefix="using System;\nusing System.Collections.Generic;\nusing System.Linq;\nusing System.Threading.Tasks;\n"
for port in manifest['ports']:
    source=(root/'vendor/bocchi-4.3.0.0'/port['source']).read_text(encoding='utf-8-sig')
    source=re.sub(r'^using (BOCCHI\.|Ocelot\.).*\n','',source,flags=re.M)
    source=re.sub(r'^namespace [^\n]+;', 'namespace BOCCHI.Modules.Carrots.Upstream43;', source, count=1, flags=re.M)
    source=prefix+source
    for patch in port['patches']:
        assert patch['before'] in source, f"Missing adaptation in {port['source']}"
        source=source.replace(patch['before'],patch['after'], -1 if patch.get('all') else 1)
    assert source==(root/port['target']).read_text(encoding='utf-8'), f"Unrecorded port change: {port['target']}"
north=(root/'vendor/bocchi-4.3.0.0/BOCCHI.Common/Data/Zones/Implementations/NorthHorn/NorthHorn.cs').read_text(encoding='utf-8-sig')
data=north[north.index('    private static readonly AethernetData BaseCamp'):north.index('    protected override uint BasecampPlaceNameId')]
pads=north[north.index('    public override List<CarrotData> GetCarrotData() =>'):]
pads=pads.replace('public override List<CarrotData> GetCarrotData() =>','public static readonly CarrotData[] Pads =')
pads=re.sub(r'\n}\s*$','',pads)
expected='using System.Collections.Generic;\nusing System.Numerics;\nnamespace BOCCHI.Modules.Carrots.Upstream43;\n\npublic static class NorthHornData\n{\n'+data+'\n    public static readonly AethernetData[] Aetherytes =\n    [BaseCamp, TheCrownOfKarnak, SinkingSanctuary, SuspendedMasonry, MolderingOutskirts, UnhallowedHamlet];\n\n'+pads+'\n}\n'
assert expected==(root/'BOCCHI/Modules/Carrots/Upstream43/NorthHornData.cs').read_text(encoding='utf-8')
module=(root/'BOCCHI/Modules/Carrots/CarrotsModule.cs').read_text(encoding='utf-8')
assert 'FullHunter.Tick();' in module and 'FullHunter.Start()' in module and 'FullHunter.Draw()' in module
assert 'IsInSouthHorn())\n        {\n            hunter.Update();' in module
print(f"Verified active full upstream CarrotHunterService {manifest['tag']} ({manifest['commit']}), {len(manifest['ports'])} ported files, authored pads/aethernets, {len(manifest['preserved'])} preserved sources and {len(navigation)} documented navigation adaptations.")
