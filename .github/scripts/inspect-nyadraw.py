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
        print('@@PACKAGE@@',json.dumps(info,ensure_ascii=False),flush=True)
    dirs.append(dest)
oldfiles,newfiles=(p['files'] for p in report['packages'])
for name in sorted(oldfiles.keys()|newfiles.keys()):
    if oldfiles.get(name)!=newfiles.get(name):
        item={'path':name,'old':oldfiles.get(name),'new':newfiles.get(name)}
        report['changedFiles'].append(item)
        print('@@CHANGED_FILE@@',json.dumps(item,ensure_ascii=False),flush=True)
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
output_budget=220000
for name in sorted(files[0].keys()|files[1].keys()):
    texts=[m[name].read_text(encoding='utf-8-sig',errors='replace').replace('\r\n','\n') if name in m else '' for m in files]
    if texts[0]==texts[1]: continue
    diff=''.join(difflib.unified_diff(texts[0].splitlines(True),texts[1].splitlines(True),fromfile='1.15.1.8/'+name,tofile='1.15.1.9/'+name,n=4))
    item={'path':name,'oldLength':len(texts[0]),'newLength':len(texts[1]),'diffLength':len(diff),'diff':diff}
    report['sourceChanges'].append(item)
    print('@@SOURCE_META@@',json.dumps({k:v for k,v in item.items() if k!='diff'},ensure_ascii=False),flush=True)
    if output_budget>0:
        emitted=diff[:min(60000,output_budget)]
        output_budget-=len(emitted)
        for i in range(0,len(emitted),6000):
            print('@@DIFF_CHUNK@@',json.dumps({'path':name,'index':i,'content':emitted[i:i+6000]},ensure_ascii=False),flush=True)
(root/'report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print('@@COMPLETE@@',json.dumps({'changedPackageFiles':len(report['changedFiles']),'changedSources':len(report['sourceChanges']),'remainingOutputBudget':output_budget}),flush=True)
