"""Metadata-only public release comparison on GitHub runners. Never execute the plugin."""
import difflib, hashlib, json, os, pathlib, re, subprocess, urllib.request, zipfile
root=pathlib.Path(os.environ['RUNNER_TEMP'])/'nyadraw-review'
root.mkdir()
versions=[
('1.15.1.8','1f55ea31b147983106c2a1bad5338b836c5e953e','16ed622da108ed2fce8535cc80574023bd742439'),
('1.15.1.9','d1263bbdb0d5da82252cb513364bfa4c9235f86e','a6d49019e481b00629f24310c007b8d5e01391b7')]
report={'packages':[],'changedFiles':[],'sourceChanges':[]}
dirs=[]
for version,commit,expected in versions:
    url=f'https://raw.githubusercontent.com/NiGuangOwO/DalamudPlugins/{commit}/plugins/NyaDraw/latest.zip'
    with urllib.request.urlopen(urllib.request.Request(url,headers={'User-Agent':'NyaDraw-public-version-review'}),timeout=60) as response:
        data=response.read(32*1024*1024)
    assert hashlib.sha1(b'blob '+str(len(data)).encode()+b'\0'+data).hexdigest()==expected,'Published ZIP identity mismatch'
    archive=root/(version+'.zip')
    archive.write_bytes(data)
    dest=root/version
    dest.mkdir()
    with zipfile.ZipFile(archive) as z:
        assert sum(i.file_size for i in z.infolist())<128*1024*1024
        files={}
        for item in z.infolist():
            if item.is_dir(): continue
            name=item.filename.replace('\\','/')
            target=(dest/name).resolve()
            assert target.is_relative_to(dest.resolve()),'Invalid archive path'
            target.parent.mkdir(parents=True,exist_ok=True)
            content=z.read(item);target.write_bytes(content)
            files[name]={'size':len(content),'sha256':hashlib.sha256(content).hexdigest()}
        info={'version':version,'url':url,'sha256':hashlib.sha256(data).hexdigest(),'files':files}
        report['packages'].append(info)
        print('@@PACKAGE@@',json.dumps({'version':version,'sha256':info['sha256']},ensure_ascii=False),flush=True)
    dirs.append(dest)
oldfiles,newfiles=(p['files'] for p in report['packages'])
for name in sorted(oldfiles.keys()|newfiles.keys()):
    if oldfiles.get(name)!=newfiles.get(name):
        item={'path':name,'old':oldfiles.get(name),'new':newfiles.get(name)}
        report['changedFiles'].append(item)
        print('@@CHANGED_FILE@@',json.dumps({'path':name},ensure_ascii=False),flush=True)
        if pathlib.Path(name).suffix.lower() in ('.json','.txt','.md','.cs','.csv'):
            texts=[(p/name).read_text(encoding='utf-8-sig',errors='replace') if (p/name).exists() else '' for p in dirs]
            diff=''.join(difflib.unified_diff(texts[0].splitlines(True),texts[1].splitlines(True),fromfile='old/'+name,tofile='new/'+name))
            print('@@TEXT_DIFF@@',json.dumps({'path':name,'diff':diff[:40000]},ensure_ascii=False),flush=True)
tool=pathlib.Path(os.environ['RUNNER_TEMP'])/'ilspy'/'ilspycmd'
sources=[]
for dest in dirs:
    dlls=list(dest.rglob('NyaDraw.dll'))
    assert len(dlls)==1,dlls
    dll=dlls[0]
    source=root/(dest.name+'-source')
    proc=subprocess.run([str(tool),'-p','-o',str(source),'-r',str(dll.parent),str(dll)],capture_output=True,text=True,timeout=420)
    print('@@DECOMPILE@@',json.dumps({'version':dest.name,'exit':proc.returncode,'stderr':proc.stderr[-4000:],'stdout':proc.stdout[-2000:]}),flush=True)
    assert proc.returncode==0,'Metadata decompilation failed'
    sources.append(source)
files=[{str(p.relative_to(s)):p for p in s.rglob('*.cs')} for s in sources]

focus=['NyaDraw/Configuration.cs','NyaDraw/Plugin.cs','NyaDraw.Integration/AOEInfoDto.cs',
'NyaDraw.Vfx/StaticVfx.cs','NyaDraw.ModuleSetup/BaseModule.cs',
'NyaDraw.Modules.Dawntrail.大型任务.M5/DancingGreen.cs',
'NyaDraw.Modules.Dawntrail.大型任务.M6/SugarRiot.cs',
'NyaDraw.Modules.Dawntrail.大型任务.M7/BruteAbombinator.cs',
'NyaDraw.Modules.Dawntrail.幻巧战.月读幻巧战/月读幻巧战.cs']
for name in focus:
    for version,m in zip(('old','new'),files):
        if name not in m: continue
        text=m[name].read_text(encoding='utf-8-sig',errors='replace')
        if name in ('NyaDraw.Vfx/StaticVfx.cs','NyaDraw.ModuleSetup/BaseModule.cs'):
            continue
        print('@@FOCUS@@',json.dumps({'version':version,'path':name,'content':text[:13000]},ensure_ascii=False),flush=True)
# Named public module additions/removals (an obfuscation rename alone is not proof a module was removed).
for side,m in zip(('old','new'),files):
    names=sorted(p for p in m if p.startswith('NyaDraw.Module'))
    print('@@MODULE_COUNTS@@',json.dumps({'version':side,'count':len(names),'M5':[p for p in names if '/DancingGreen.' in p or '.M5/' in p],'M6':[p for p in names if '.M6/' in p],'M7':[p for p in names if '.M7/' in p]},ensure_ascii=False),flush=True)
budget=105000
for version,m in zip(('old','new'),files):
    for name,file in m.items():
        text=file.read_text(encoding='utf-8-sig',errors='replace')
        if '.Module' in name or '.NekoVerifier' in name: continue
        needles=r'IDtrBar|ShowDtr|BossModDuties|BossModReborn|UseBossMod|AutoDrawBossMod|AOEInfoDto|BossMod\.'
        lines=text.splitlines()
        hits=[i for i,line in enumerate(lines) if re.search(needles,line)]
        if not hits: continue
        print('@@HITS_META@@',json.dumps({'version':version,'path':name,'length':len(text),'hits':len(hits)},ensure_ascii=False),flush=True)
        used=set()
        excerpts=[]
        for i in hits[:18]:
            for n in range(max(0,i-6),min(len(lines),i+12)):
                if n not in used:
                    used.add(n)
                    excerpts.append(f'{n+1}: {lines[n]}')
        excerpt='\n'.join(excerpts)[:24000]
        if budget>0:
            excerpt=excerpt[:budget]
            budget-=len(excerpt)
            print('@@HITS@@',json.dumps({'version':version,'path':name,'content':excerpt},ensure_ascii=False),flush=True)
# Diff core source after normalizing obfuscator-generated names, not natural feature names.
def norm(text):
    return re.sub(r'\b(?=[A-Za-z0-9_]{17,}\b)(?=[A-Za-z0-9_]*[0-9])[A-Za-z_][A-Za-z0-9_]*\b','OBF',text)
for name in ['NyaDraw.Vfx/StaticVfx.cs','NyaDraw.ModuleSetup/BaseModule.cs']:
    texts=[norm(m[name].read_text(encoding='utf-8-sig',errors='replace')) for m in files]
    diff=''.join(difflib.unified_diff(texts[0].splitlines(True),texts[1].splitlines(True),n=5))
    print('@@NORMALIZED@@',json.dumps({'path':name,'diff':diff[:27000]},ensure_ascii=False),flush=True)

for version,m in zip(('old','new'),files):
    targets={str(i):[] for i in (1019,1021,1023,1067)}
    combat=[]
    for name,file in m.items():
        text=file.read_text(encoding='utf-8-sig',errors='replace')
        for target in targets:
            if re.search(r'GroupID\s*=\s*'+target+r'u?\b',text):
                targets[target].append({'path':name,'lines':[l.strip() for l in text.splitlines() if 'GroupID' in l]})
        if 'EnableCombatRecord' in text:
            lines=text.splitlines()
            hits=[i for i,l in enumerate(lines) if 'EnableCombatRecord' in l]
            combat.append({'path':name,'excerpts':['\n'.join(lines[max(0,i-5):i+12]) for i in hits]})
    print('@@TARGET_MODULES@@',json.dumps({'version':version,'groupIds':targets},ensure_ascii=False),flush=True)
    print('@@COMBAT_RECORD@@',json.dumps({'version':version,'references':combat},ensure_ascii=False),flush=True)
# Focused complete bridge bodies for height / shape / refresh behavior.
for version,m in zip(('old','new'),files):
    for name,file in m.items():
        text=file.read_text(encoding='utf-8-sig',errors='replace')
        if 'List<AOEInfoDto>' not in text or 'GetIpcSubscriber' not in text: continue
        print('@@BRIDGE@@',json.dumps({'version':version,'path':name,'content':text[:33000]},ensure_ascii=False),flush=True)
(root/'report.json').write_text(json.dumps({'focus':focus,'completed':True}),encoding='utf-8')
print('@@COMPLETE@@',flush=True)
