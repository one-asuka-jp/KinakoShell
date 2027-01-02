import os, secrets, subprocess, time, http.client, json, sys, tempfile
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from viewer import fingerprint, signed, ec

write, read = secrets.token_hex(32), secrets.token_hex(32)
keys = [ec.generate_private_key(ec.SECP256R1()) for _ in range(3)]
home = tempfile.TemporaryDirectory()
def start():
    proc = subprocess.Popen(["dotnet", sys.argv[1]], env=dict(os.environ, KINAKO_WRITE_KEY=write,
        HOME=home.name, XDG_DATA_HOME=home.name))
    for _ in range(60):
        try:
            req('/challenge',401)
            return proc
        except ConnectionRefusedError:
            time.sleep(.1)
    proc.terminate()
    raise TimeoutError()

def req(path, status, method='GET', body=b'', headers=None, admin=False):
    conn = http.client.HTTPConnection('127.0.0.1',18742 if admin else 18741,timeout=3)
    h = dict(headers or {})
    if admin: h['Authorization']='Bearer '+write
    if admin: h['X-Session']=read
    conn.request(method,path,body,h)
    response=conn.getresponse()
    assert response.status == status, (method,path,response.status,status)
    if path=='/events' and status==200: return response
    payload=response.read()
    if path=='/challenge' and payload:
        data=json.loads(payload)
        assert data['session']==read
        return data['nonce']
    if status!=200: assert not payload
    return json.loads(payload) if payload else None

ledger = {}
def sync(minutes=10,status=200):
    return req(f'/v6/start?minutes={minutes}',status,'POST',json.dumps(ledger),{'Content-Type':'application/json'},True)

def control(method='PUT',body=b'first'):
    if method=='POST': return sync()
    return req('/v4/session',200,method,body,admin=True)

def manage(i,action,status=204,name=None):
    data=dict(fingerprint=fingerprint(keys[i]),action=action,name='VM'+str(i) if name is None else name)
    req('/v4/manage',status,'POST',json.dumps(data),{'Content-Type':'application/json'},True)

    if status==204 and action in ('register','registerApprove','ban','revoke','unban'):
        ledger[data['fingerprint']] = dict(name=data['name'],policy={'ban':'banned','revoke':'revoked'}.get(action,'known'))

def signature(i,path):
    return signed(keys[i],read,req('/challenge',200),path,'same-label')

def get(i,status=200,path='/tail'):
    return req(path,status,headers=signature(i,path))

def post(i, message, status, proof=None):
    headers = proof or signed(keys[i], read, req('/challenge',200), '/chat', 'same-label', message)
    req('/chat', status, 'POST', message.encode(), headers)

def event(stream):
    line=stream.readline()
    assert line.startswith(b'data: ') and stream.readline()==b'\n'
    return json.loads(line[6:])

def frame(stream):
    return event(stream)['text']

proc=start()
try:
    # Kill only the child we launched, while a frame and chat are public.
    control('POST')
    get(0,202)
    manage(0,'register')
    manage(0,'approve')
    control(body=b'old-screen')
    req('/v4/chat',204,'POST',b'old-chat',admin=True)
    assert get(0)['text']=='old-screen'
    assert get(0,200,'/chat')[-1]['message']=='old-chat'
    stale = signature(0,'/tail')
    proc.kill()
    proc.wait(timeout=5)
    proc=start()
    req('/tail',401,headers=stale)
    read=secrets.token_hex(32)
    fresh=sync()
    assert not fresh['viewers'] and not fresh['chat']
    req('/tail',401,headers=stale)
    get(0,202)
    manage(0,'approve')
    get(0,423)
    assert get(0,200,'/chat')==[]
    control('DELETE')
    ledger.clear()
    read=secrets.token_hex(32)
    print('PASS abrupt Receiver exit: previous authorization, screen and chat cleared')
    req('/v4/manage',404,'POST')
    req('/v3/session',404,'POST',admin=True)
    req('/v4/session',404,'POST',headers={'X-Session':read,'Authorization':'Bearer '+read})
    def timed(route, minutes, status=200):
        if route=='start': return sync(minutes,status)
        return req(f'/v5/{route}?minutes={minutes}', status, 'POST', admin=True)
    req('/v5/start?minutes=10',404,'POST',admin=True)
    req('/v4/session',409,'POST',admin=True)
    req('/v6/legacy',404)
    assert req('/v6/legacy',200,admin=True)=={}
    timed('start',5,400)
    timed('start',1441,400)
    timed('extend',10,409)
    assert 359 <= timed('start',6)['seconds'] <= 360
    timed('extend',0,400)
    assert 719 <= timed('extend',6)['seconds'] <= 720
    timed('remaining',0,400)
    timed('remaining',1441,400)
    assert 59 <= timed('remaining',1)['seconds'] <= 60
    assert 1799 <= timed('remaining',30)['seconds'] <= 1800
    assert 2159 <= timed('extend',6)['seconds'] <= 2160
    print('PASS manual shortening, replacement, bounds and later additive extension')
    control('DELETE')
    timed('extend',6,409)
    timed('remaining',10,409)
    print('PASS duration bounds, additive extension, stopped session rejection')
    control('POST')
    req('/tail',401)
    req('/tail',401,headers={'Authorization':'Bearer '+read})
    req('/events',401)
    req('/events',401,headers=signature(0,'/tail'))
    forged=signature(0,'/tail')
    forged['X-Kinako-Key']=signature(1,'/tail')['X-Kinako-Key']
    req('/tail',401,headers=forged)
    assert control('PATCH')['viewers']==[]
    get(0,202)
    get(1,202)
    req('/tail',202,headers={**signature(2,'/tail'),'X-Kinako-Test':'1'})
    assert not next(v for v in control('PATCH')['viewers'] if v['fingerprint']==fingerprint(keys[2]))['test']
    assert len(control('PATCH')['viewers'])==3
    manage(0,'approve',409)
    for i in [0,1]:
        manage(i,'register')
        get(i,202)
        manage(i,'approve')
    manage(2,'reject')
    get(2,403)
    for i in range(4):
        keys.append(ec.generate_private_key(ec.SECP256R1()))
        get(i+3,202 if i<3 else 429)
    print("PASS no read token, explicit registration and unknown key throttling")
    get(0,423)
    post(1,'chat while locked',204)
    assert get(0,200,'/chat')[0]['message']=='chat while locked'
    get(1,423)
    assert control('PATCH')['reads']==0
    control()
    post(2,'denied',403)
    post(3,'pending',202)
    proof = signed(keys[0], read, req('/challenge',200), '/chat', 'same-label', 'hello')
    post(0,'changed',401,proof)
    post(0,'hello',401,proof)
    post(0,'x'*501,400)
    post(0,'こんにちは',204)
    req('/v4/chat',204,'POST',b'reply',admin=True)
    lines = get(1,200,'/chat')
    assert lines == control()['chat'] and len(lines)==3
    lines=lines[1:]
    assert lines[0]['fingerprint']==fingerprint(keys[0]) and lines[0]['message']=='こんにちは'
    assert lines[1]['code']=='HOST' and control()['reads']==0
    print('PASS chat signature, roles, lock, approval and read counts')
    proof=signature(0,'/tail')
    assert req('/tail',200,headers=proof)['text']=='first'
    req('/tail',401,headers=proof)
    assert get(0)['text']=='first'
    assert control()['reads']==1
    a=get(0,200,'/events')
    b=get(1,200,'/events')
    assert frame(a)==frame(b)=='first'
    assert control()['reads']==2
    old=get(0)
    timed('extend',6)
    for connection in [a,b]:
        changed=event(connection)
        assert changed['expiresAt']!=old['expiresAt'] and changed['revision']==old['revision']
    assert control()['reads']==2
    extra=get(0,200,"/events")
    assert frame(extra)=="first"
    get(0,429,"/events")
    print('PASS deadline SSE without read inflation')
    control('PATCH')
    assert a.read()==b'' and b.read()==b''
    def review():
        return req('/v5/review',200,'PUT',b'[MASKED]',admin=True)
    assert not review()['reviewClosed']
    assert get(0)['text']=='[MASKED]'
    assert not review()['reviewClosed']
    once=get(1,200,'/events')
    assert frame(once)=='[MASKED]'
    time.sleep(2)
    assert not review()['reviewClosed']
    assert get(0)['text']==get(1)['text']=='[MASKED]'
    control('PATCH')
    assert once.read()==b''
    get(0,423)
    assert not review()['reviewClosed']
    assert get(1)['text']==get(0)['text']=='[MASKED]'
    assert not review()['reviewClosed']
    print('PASS repeated reads after all viewers received the text, manual SSE close and republication')
    control('PATCH')
    control()
    a=get(0,200,'/events')
    b=get(1,200,'/events')
    assert frame(a)==frame(b)=='first'
    def viewer0():
        return next(v for v in control()['viewers'] if v['fingerprint']==fingerprint(keys[0]))
    before=viewer0()
    manage(0,'register',409,name='   ')
    manage(0,'register',name='Renamed')
    after=viewer0()
    assert after['name']=='Renamed' and after['state']=='approved'
    assert before['approvedAt']==after['approvedAt'] and after['active']==1
    manage(0,'disconnect')
    manage(0,'register',name='Updated')
    assert viewer0()['state']=='pending' and viewer0()['name']=='Updated'
    print('PASS rename while streaming and pending')
    post(0,'again',202)
    get(0,202)
    manage(0,'approve')
    control(body=b'second')
    assert a.read()==b'' and frame(b)=='second'
    manage(2,'restore')
    restored=next(v for v in control('PATCH')['viewers'] if v['fingerprint']==fingerprint(keys[2]))
    assert restored['state']=='unknown'
    manage(2,'registerApprove')
    manage(2,'registerApprove',409)
    assert any(v['state']=='approved' and v['approvedAt'] and v['name']=='VM2' for v in control('PATCH')['viewers'])
    manage(2,'reject')
    manage(2,'revoke',409)
    manage(2,'allowAgain')
    manage(2,'allowAgain',409)
    manage(1,'reject')
    assert b.read()==b''
    get(1,403)
    manage(1,'revoke',409)
    manage(1,'restore')
    get(1,202)
    manage(1,'reject')
    get(1,403)
    manage(1,'ban')
    manage(1,'allowAgain',409)
    get(1,403)
    get(1,403,'/chat')
    manage(1,'register',409)
    manage(0,'revoke',409)
    manage(0,'ban')
    manage(0,'revoke')
    manage(0,'register',409)
    post(0,'again',403)
    get(0,403)
    manage(0,'unban',409)
    assert control('DELETE')['viewers']==[]
    read=secrets.token_hex(32)
    control('POST')
    assert control()['chat']==[]
    assert req('/v5/blacklist',200,admin=True)=={fingerprint(keys[1]):'VM1'}
    manage(0,'unban',409)
    manage(1,'unban')
    get(4,202)
    manage(4,'reject')
    get(4,403)
    manage(4,'ban')
    manage(4,'revoke')
    manage(4,'unban',409)
    get(4,403)
    print('PASS blacklist-only revocation with and without a viewer row')
    assert req('/v5/blacklist',200,admin=True)=={}
    get(1,202)
    manage(1,'ban')
    control('DELETE')
    print('PASS signed requests, replay, approval, session rejection, isolated disconnect and blocking')
    proc.terminate()
    proc.wait(timeout=5)
    read=secrets.token_hex(32)
    proc=start()
    control('POST')
    assert req('/v6/legacy',200,admin=True)=={}
    get(0,403)
    get(1,403)
    get(2,202)
    assert control('PATCH')['viewers'][-1]['state']=='pending'
    get(3,202)
    assert control('PATCH')['viewers'][-1]['state']=='unknown'
    manage(1,'unban')
    get(1,202)
    manage(1,'approve')
    control(body=b'token=[MASKED]')
    assert get(1)['text']=='token=[MASKED]'
    stream=get(1,200,'/events')
    assert frame(stream)=='token=[MASKED]'
    control('PATCH')
    assert stream.read()==b''
    get(1,423)
    req('/v4/chat',204,'POST',b'paused',admin=True)
    assert get(1,200,'/chat')[-1]['message']=='paused'
    get(1,423)
    print('PASS restart persistence, unban, masked publication, SSE lock')
    control('PATCH')
    for _ in range(7):
        control(body=b'[MASKED]')
        assert get(1)['text']=='[MASKED]'
        time.sleep(5)
    assert get(1)['text']=='[MASKED]'
    control('PATCH')
    get(1,423)
    print('PASS persistent publication and explicit lock')
    time.sleep(11)
    req('/challenge',401)
    print('PASS lease expiry')
    control('POST')
    assert not review()['reviewClosed']
    for _ in range(5):
        time.sleep(5)
        assert not review()['reviewClosed']
    time.sleep(5.2)
    assert review()['reviewClosed']
    print('PASS unattended review timeout despite heartbeats')
    for _ in range(60): req("/challenge",200,headers={"X-Forwarded-For":"100.64.0.1"})
    req("/challenge",429,headers={"X-Forwarded-For":"100.64.0.1"})
    req("/challenge",200,headers={"X-Forwarded-For":"100.64.0.2"})
    print("PASS separate challenge budgets")
finally:
    proc.terminate()
    proc.wait(timeout=5)
    home.cleanup()
