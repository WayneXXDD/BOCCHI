"""Read the public release on the CI runner; never load or execute its plugin DLL."""
import hashlib, json, os, pathlib, re, subprocess, urllib.request, zipfile
root=pathlib.Path(os.environ['RUNNER_TEMP'])/'occulthelper-inspection'
root.mkdir()
archive=root/'release.zip'
url='https://github.com/t3knical/DalamudPlugins/releases/download/OccultHelper-v2.1.9.5/OccultHelper.zip'
with urllib.request.urlopen(urllib.request.Request(url,headers={'User-Agent':'OccultHelper-public-release-review'}),timeout=60) as response:
    data=response.read(16*1024*1024)
assert hashlib.sha256(data).hexdigest()=='791897ccd1e9d6293a55f380fe9fa924bbc43c474f3c93b905eac3b09685cfd8'
archive.write_bytes(data)
dest=root/'extracted'
dest.mkdir()
with zipfile.ZipFile(archive) as z:
    assert sum(i.file_size for i in z.infolist()) < 128*1024*1024
    print('@@PACKAGE@@',json.dumps({'url':url,'sha256':hashlib.sha256(data).hexdigest(),'files':[i.filename for i in z.infolist()]}))
    for item in z.infolist():
        target=(dest/item.filename).resolve()
        assert target.is_relative_to(dest.resolve()),'Invalid archive path'
        if item.is_dir(): continue
        target.parent.mkdir(parents=True,exist_ok=True)
        target.write_bytes(z.read(item))
dlls=list(dest.rglob('OccultHelper.dll'))
assert len(dlls)==1,dlls
dll=dlls[0]
tool=pathlib.Path(os.environ['RUNNER_TEMP'])/'ilspy'/'ilspycmd'
def run(args,timeout=90):
    proc=subprocess.run([str(tool),*args],text=True,capture_output=True,timeout=timeout)
    assert proc.returncode==0,proc.stderr[-6000:]
    return proc.stdout
assemblies=sorted(dest.glob('OccultHelper*.dll'))+sorted(dest.glob('Ocelot.Pathfinding.dll'))
targets=[]
for assembly in assemblies:
    listing=run(['-l','c',str(assembly)])
    types=[line.removeprefix('Class ').strip() for line in listing.splitlines() if line.startswith('Class ')]
    relevant=[name for name in types if re.search(r'carrot|hunt|route|pathfind|zone|aethernet|mountwait|dismount|defence|defense',name,re.I)]
    print('@@RELEVANT_TYPES@@',json.dumps({'assembly':assembly.name,'types':relevant}))
    for name in types:
        if '<' in name or '+' in name or 'Anonymous' in name or '.DevTools.' in name: continue
        if any(name.startswith(parent+'.') for parent in types if parent != name): continue
        if ('carrot' in name.lower()
            or re.search(r'\.(HuntRoutePlanner|HuntRouteOptimizer|RouteOptimizer|RouteOptimization|HuntSelfDefenceService|WalkStuckWatch|EmptyPadConfirm|TreasureConfig|NorthHorn|SouthHorn|MountWait|DismountAssist|InventoryItemAssist|TreasurePathing|CampReturnSession)$',name)):
            targets.append((assembly,name))
targets=sorted(set(targets),key=lambda pair:('carrot' not in pair[1].lower(),pair[1]))[:36]
for assembly,name in targets:
    source=run(['-t',name,'-r',str(dll.parent),str(assembly)])
    print('@@SOURCE_META@@',json.dumps({'assembly':assembly.name,'type':name,'length':len(source)}))
    for i in range(0,min(len(source),130000),6000):
        print('@@SOURCE_CHUNK@@',json.dumps({'type':name,'index':i,'content':source[i:i+6000]}))
for file in dest.rglob('*'):
    if file.is_file() and file.suffix.lower() in ('.json','.txt','.md') and re.search(r'carrot|hunt',file.name,re.I):
        text=file.read_text(encoding='utf-8-sig',errors='replace')
        print('@@DATA@@',json.dumps({'path':str(file.relative_to(dest)),'length':len(text),'content':text[:20000]}))
print('@@INSPECTION_COMPLETE@@')
