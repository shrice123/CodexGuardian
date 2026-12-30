import os,subprocess,shutil,pathlib,tempfile,json,time,queue,threading
import http.server,sys
bodies=[]
class Handler(http.server.BaseHTTPRequestHandler):
 def log_message(self,*args): pass
 def do_POST(self):
  data=self.rfile.read(int(self.headers['Content-Length']))
  print('post',self.path,len(data),self.headers.get('Content-Encoding','plain'),flush=True)
  bodies.append(data)
  if len(bodies)>=2:
   self.send_error(400)
   return
  time.sleep(1.5)
  self.send_response(200)
  self.send_header('Content-Type','text/event-stream')
  self.end_headers()
  m=dict(type="message",id="msg_1",role="assistant",status="completed",content=[dict(type="output_text",text="Step one.")])
  for o in [dict(type="response.created",response=dict(id="resp_1",status="in_progress",output=[])),dict(type="response.output_item.added",output_index=0,item={**m,'content':[],'status':'in_progress'}),dict(type="response.output_text.delta",item_id="msg_1",output_index=0,content_index=0,delta="Step one."),dict(type="response.output_item.done",output_index=0,item=m),dict(type="response.completed",response=dict(id="resp_1",status="completed",output=[m],usage=dict(input_tokens=100,output_tokens=20,total_tokens=120)))]:
   self.wfile.write(('event: '+o['type']+'\ndata: '+json.dumps(o)+'\n\n').encode());self.wfile.flush()
srv=http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler)
threading.Thread(target=srv.serve_forever,daemon=True).start()
scratch=tempfile.TemporaryDirectory(dir=pathlib.Path(__file__).resolve().parent,prefix='cli-')
root=pathlib.Path(scratch.name)
env={k:v for k,v in os.environ.items() if not k.startswith(('CODEX_','OPENAI_'))}
env['CODEX_HOME']=str(root)
(root/'config.toml').write_text('model_provider="fixture"\nmodel="gpt-5.4"\n[windows]\nsandbox="unelevated"\n[model_providers.fixture]\nname="fixture"\nbase_url="http://127.0.0.1:'+str(srv.server_port)+'/v1"\nwire_api="responses"\nrequest_max_retries=0\nstream_max_retries=0\n')
p=subprocess.Popen([shutil.which('codex.exe'),'app-server','--stdio'],env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,encoding='utf8')
q=queue.Queue()
def read():
 for l in p.stdout:
  x=json.loads(l)
  if 'id' in x:q.put(x)
  elif x.get('method') in ['thread/goal/updated','turn/started','turn/completed','error']:print(x['method'],str(x['params'].get('goal',{}).get('status','')),str(x['params'].get('turn',{}).get('status','')))
threading.Thread(target=read,daemon=True).start()
def call(m,**args):
 print(json.dumps(dict(id=1,method=m,params=args)),file=p.stdin,flush=True)
 r=q.get(timeout=12)
 if 'error' in r:print(m,'error',str(r['error'])[:180])
 return r.get('result',{})
call('initialize',clientInfo=dict(name='codex_guardian',title='Codex Guardian',version='0.5.6'),capabilities=dict(experimentalApi=True))
print('{"method":"initialized","params":{}}',file=p.stdin,flush=True)
side=os.getenv('GUARDIAN_FIXTURE_SIDE')=='1'
t=call('thread/start',historyMode='paginated',ephemeral=False,threadSource='user',approvalPolicy='never',sandbox='read-only',cwd=str(root))['thread']['id']
if side:
 parent=env['GUARDIAN_PARENT']=t
 first=call('turn/start',threadId=t,input=[dict(type='text',text='PARENT-MARKER')])['turn']['id']
 for _ in range(40):
  time.sleep(.2)
  if call('thread/turns/list',threadId=t,limit=1,itemsView='notLoaded')['data'][0]['status']=='completed':break
 else:raise AssertionError('parent not ready')
 bodies.clear()
 def attach():
  return call('thread/fork',threadId=parent,attachToSource=True,beforeTurnId=first,excludeTurns=True,threadSource='user',approvalPolicy='never',sandbox='read-only',cwd=str(root))['thread']['id']
 sibling=attach()
 call('thread/name/set',threadId=sibling,name='Unrelated fixture')
 def snapshot(tid):
  info=call('thread/read',threadId=tid,includeTurns=False)['thread']
  return info['name'],pathlib.Path(info['path']).read_bytes()
 before=[snapshot(x) for x in [parent,sibling]]
 assert before[1][0]=='Unrelated fixture'
 t=attach()
print("seed",call('thread/goal/set',threadId=t,origin='automatic',objective='Local fixture only: compare both images. Reach the intended state.',status='active',tokenBudget=4096)['goal']['status'])
for i in range(32):
 time.sleep(.4)
 state=call('thread/goal/get',threadId=t)['goal']
 if state['status']=='blocked':break
assert state['status']=='blocked' and state['tokensUsed']==120,state['status']
p.stdin.close();p.wait(8)
bodies.clear()
import uuid,struct,base64,zlib,random
def chunk(k,d):return struct.pack('>I',len(d))+k+d+struct.pack('>I',zlib.crc32(k+d)&0xffffffff)
def fixture(seed):
 rng=random.Random(seed)
 raw=b''.join(b'\0'+rng.randbytes(1440*3) for _ in range(850))
 return 'data:image/png;base64,'+base64.b64encode(b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',1440,850,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(raw))+chunk(b'IEND',b'')).decode()
u=str(uuid.uuid4())
ctx=dict(type='turn_context',payload=dict(turn_id=u,collaboration_mode=dict(mode='default'),model='gpt-5.4',effort='medium'))
msg=dict(type='response_item',payload=dict(type='message',role='user',content=[dict(type='input_text',text='Compare the two images. Verify the color difference.'),dict(type='input_image',image_url=fixture(7)),dict(type='input_image',image_url=fixture(9))]))
record=root/'fixture.jsonl'
# Verify what each new CLI thread actually receives, including after two more hops.
key='SILENT-CLI-052'
note=dict(status='active',goal='cli fixture',constraints='do not restart',done=key,running='worker 73',next='read receipt',issues='',decisions='',artifacts='',verify='check worker')
def item(kind,**kw):
 return json.dumps(dict(timestamp='2026-10-03T12:13:14.000Z',type='response_item',payload=dict(type=kind,call_id='call_fixture',**kw)),separators=(',',':'))+'\n'
journal=item('custom_tool_call',name='exec',status='completed',input='store("codex_guardian_checkpoint_v2",'+json.dumps(note)+')')+item('custom_tool_call_output',output='Script completed\nWall time 0.0 seconds\nOutput:\n')
def verify_note(d):
 texts=[x.get("text","") for m in d["input"] if m.get("role")=="user" for x in m.get("content",[]) if isinstance(x,dict)]
 assert any(key in text and '静默进度快照' in text and text.count(key)==1 and '【任务检查点】' not in text for text in texts), 'silent checkpoint not in user input'

record.write_text(json.dumps(ctx,separators=(',',':'))+'\n'+json.dumps(msg,separators=(',',':'))+'\n'+journal)
print('local fixture data bytes',record.stat().st_size)
r=subprocess.run([str(pathlib.Path(__file__).parent/'Live.exe'),shutil.which("codex.exe"),t,u],env=env,timeout=65)
print("exit",r.returncode,"requests",len(bodies))
assert r.returncode==0 and len(bodies)==2
for b in bodies:
 assert len(b)<700000 and b'PARENT-MARKER' not in b
 d=json.loads(b); verify_note(d)
 imgs=[x["image_url"] for m in d["input"] for x in m.get("content",[]) if isinstance(x,dict) and x.get('type')=='input_image']
 print('images',len(imgs),[len(x) for x in imgs])
 assert len(imgs)==2 and len(set(imgs))==2 and all(x.startswith("data:image/jpeg;base64,") for x in imgs)
 assert all(base64.b64decode(x.split(',')[1]).startswith(b'\xff\xd8') for x in imgs)
print('PASS real CLI / local Responses fixture / silent checkpoint')
first_images=imgs
for generation in [2,3]:
 bodies.clear()
 t,u=(root/'next.txt').read_text().splitlines()
 r=subprocess.run([str(pathlib.Path(__file__).parent/'Live.exe'),shutil.which("codex.exe"),t,u]+['next']*(generation-1),env=env,timeout=65)
 assert r.returncode==0 and len(bodies)==2
 for b in bodies:
  assert len(b)<700000 and b'PARENT-MARKER' not in b
  d=json.loads(b); verify_note(d)
  imgs=[x['image_url'] for m in d['input'] for x in m.get('content',[]) if isinstance(x,dict) and x.get('type')=='input_image']
  assert imgs==first_images
 print('PASS generation and silent checkpoint',generation)

if side:
 import sqlite3
 db=sqlite3.connect(root/'state_5.sqlite')
 children=db.execute('select id from threads where attached_thread_parent_id=? and archived=0',(parent,)).fetchall()
 assert len(children)==5 and (sibling,) in children
 assert db.execute("select count(*) from threads").fetchone()[0]==6
 paths=[db.execute('select rollout_path from threads where id=?',(x,)).fetchone()[0] for x in (parent,sibling)]
 db.close()
 assert all(pathlib.Path(path).read_bytes()==saved[1] for path,saved in zip(paths,before)), 'parent or sibling changed'
 print('PASS sibling unchanged, three attached generations, no standalone copies')
srv.shutdown()
scratch.cleanup()
