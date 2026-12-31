"""Session-scoped AI build dispatch. Pull-only devices; never retry an admitted build."""
import json
import os
from pathlib import Path
import re
import secrets
import socketserver
import tempfile
import threading
import time
import uuid

class HybridError(ValueError): pass

_WINDOWS_DANGER_RULES = [
    ("磁盘与分区操作", re.compile(r"\b(diskpart|format(\.com)?|bcdedit|vssadmin|wbadmin|cipher\s+/w|chkdsk\s+[^\n]*\/f|sfc\s+/scannow|dism(\.exe)?)\b", re.IGNORECASE)),
    ("注册表修改", re.compile(r"\breg(\.exe)?\s+(add|delete|import|restore|unload)\b|(Set-ItemProperty|New-ItemProperty|Remove-ItemProperty|Remove-Item|New-Item)\b[^\n]*(HKLM:|HKCU:|HKCR:|Registry::)", re.IGNORECASE)),
    ("系统服务与驱动控制", re.compile(r"\bsc(\.exe)?\s+(delete|stop|config|create|failure)\b|\b(Stop-Service|Set-Service|Remove-Service|New-Service|pnputil)\b", re.IGNORECASE)),
    ("防火墙与安全策略修改", re.compile(r"\bnetsh\s+advfirewall\b|\b(Set-MpPreference|Add-MpPreference|Remove-MpPreference|secedit|auditpol)\b", re.IGNORECASE)),
    ("账户与权限修改", re.compile(r"\bnet(\.exe)?\s+(user|localgroup)\b|\b(icacls|takeown|Set-Acl)\b", re.IGNORECASE)),
    ("计划任务修改", re.compile(r"\bschtasks(\.exe)?\s+/(create|delete|change)\b|\b(Register-ScheduledTask|Unregister-ScheduledTask)\b", re.IGNORECASE)),
    ("系统关机或重启", re.compile(r"\b(shutdown(\.exe)?|Restart-Computer|Stop-Computer)\b", re.IGNORECASE)),
    ("提权或绕过执行策略", re.compile(r"Start-Process\b[^\n]*-Verb\s+RunAs|\bSet-ExecutionPolicy\b|-(EncodedCommand|enc)\s+[A-Za-z0-9+/=]{12,}", re.IGNORECASE)),
    ("系统级软件安装/卸载", re.compile(r"\b(msiexec(\.exe)?|wusa(\.exe)?)\b|\b(winget|choco)\s+(install|upgrade|uninstall)\b", re.IGNORECASE)),
    ("高危递归删除", re.compile(r"((Remove-Item|ri|del|erase|rd|rmdir|rm)\b[^\n]*(-Recurse|-Force|/s\b|/q\b|-rf\b)[^\n]*([A-Za-z]:\\(Windows|Program Files|ProgramData|Users|\s|$)|\$env:SystemRoot|\$env:WINDIR|HKLM:|HKCU:))", re.IGNORECASE)),
]


def classify_windows_danger(command: str) -> list[str]:
    """Return matched risk labels for dangerous Windows commands; empty if benign."""
    if not isinstance(command, str) or not command.strip():
        return []
    risks = []
    for label, pattern in _WINDOWS_DANGER_RULES:
        if pattern.search(command):
            risks.append(label)
    return risks


class HybridBroker:
    DEVICE_TTL = 90.0
    PROBE_FRESH_SECONDS = 10.0
    MAX_LONG_POLL_SECONDS = 25.0

    def __init__(self, gateway, timeout=1200, lease=180):
        self.gateway, self.timeout, self.lease = gateway, timeout, lease
        self.lock = threading.RLock(); self.devices = {}; self.jobs = {}; self.contexts = {}
        self.probes = {}  # deviceID -> {'nonce': str, 'event': Event, 'acked': bool}
        self.waiters = {}  # deviceID -> {'event': Event, 'superseded': bool}
        self._closed = False
        self.directory = tempfile.TemporaryDirectory(prefix='agy-build-')
        self.path = str(Path(self.directory.name)/'tool.sock')
        broker = self
        class Handler(socketserver.StreamRequestHandler):
            def handle(self):
                try:
                    self.connection.settimeout(broker.timeout+30)
                    data = self.rfile.readline(65537)
                    if len(data)>65536: raise HybridError('Request too large')
                    value=json.loads(data); result=broker.tool(value['token'],value['operation'],value.get('arguments',{}))
                except Exception as e: result={'error': str(e) if isinstance(e,HybridError) else 'Build bridge unavailable'}
                self.wfile.write(json.dumps(result,ensure_ascii=False).encode()+b'\n')
        class Server(socketserver.ThreadingUnixStreamServer): daemon_threads=True
        self.server=Server(self.path,Handler); os.chmod(self.path,0o600)
        threading.Thread(target=self.server.serve_forever,daemon=True).start()

    def begin(self, sid, review_token):
        token=secrets.token_urlsafe(32); file=Path(self.directory.name)/(str(uuid.uuid4())+'.json')
        with self.lock: self.contexts[token]=(sid,review_token,file)
        file.write_text(json.dumps({'socket':self.path,'token':token})); file.chmod(0o600)
        return token,file

    def finish(self, token):
        with self.lock:
            context=self.contexts.pop(token,None)
            if context:
                context[2].unlink(missing_ok=True)
                for job in self.jobs.values():
                    if job['_token']==token and job['state'] in ('queued','running'):
                        job.update(state='cancelled',error='AI turn stopped; do not retry automatically')

    def cancel(self, sid):
        with self.lock: tokens=[t for t,c in self.contexts.items() if c[0]==sid]
        for token in tokens:self.finish(token)

    ALLOWED_PLATFORMS = {('macos','x86_64'),('windows','x86_64'),('windows','arm64')}
    ALLOWED_TOOLS = ('swift','xcodebuild','clang','cmake','node','npm','dotnet','cargo','python3','make','powershell','pwsh','wsl','msbuild','scp','ssh')

    def register(self, sid, body):
        self.gateway.get(sid)
        device=body.get('deviceID'); tools=body.get('tools',[])
        platform=body.get('platform'); arch=body.get('architecture')
        try: uuid.UUID(device)
        except (ValueError,TypeError,AttributeError): raise HybridError('Invalid device ID')
        if (platform,arch) not in self.ALLOWED_PLATFORMS:raise HybridError('Expected Intel Mac or Windows PC')
        if not isinstance(tools,list) or len(tools)>24 or any(t not in self.ALLOWED_TOOLS for t in tools):raise HybridError('Invalid toolchains')
        with self.lock:
            self.devices[(sid,device)]={
                'deviceID':device,'platform':platform,'architecture':arch,'tools':tools,
                'elevated':bool(body.get('elevated',False)),
                'scpAvailable':bool(body.get('scpAvailable',False)),
                'seen':time.monotonic()
            }
        return {'registered':True,'accountProfile':self.gateway.account_profile}

    def inspect(self,sid):
        cwd=Path(self.gateway.get(sid)['cwd']); hints=[]
        if (cwd/'Package.swift').is_file() or any(cwd.glob('*.xcodeproj')) or any(cwd.glob('*.xcworkspace')):hints.append('macos')
        if any(cwd.glob('*.sln')) or any(cwd.glob('*.csproj')) or any(cwd.glob('src/*/*.csproj')) or (cwd/'Directory.Build.props').is_file() or (cwd/'build-manifest.json').is_file():hints.append('windows')
        if (cwd/'package.json').is_file():hints.append('server-web (unless Electron/macOS/Windows native packaging is requested)')
        if (cwd/'CMakeLists.txt').is_file() or (cwd/'Cargo.toml').is_file():hints.append('server by default; macos/windows for native targets')
        now = time.monotonic()
        with self.lock:
            by_id = {}
            for target_sid in (sid,'*'):
                for (s,_),d in self.devices.items():
                    age = now - d['seen']
                    if s==target_sid and age < self.DEVICE_TTL:
                        did = d['deviceID']
                        if did not in by_id or d['seen'] > by_id[did]['seen']:
                            by_id[did] = d
            ordered = sorted(by_id.values(), key=lambda x: x['seen'], reverse=True)
            devices = []
            for d in ordered:
                item = {k:v for k,v in d.items() if k!='seen'}
                item['lastSeenAgo'] = round(max(0.0, now - d['seen']), 1)
                item['longPolling'] = d['deviceID'] in self.waiters
                devices.append(item)
        return {
            'devices':devices,
            'recentJobs': self._recent_jobs(sid),
            'projectHints':hints,
            'server':{'platform':'linux','architecture':os.uname().machine},
            'policy':'Use the server native terminal for web/Linux tasks. Use build for macOS or Windows native targets; inspect manifests and user intent, not filename alone. For pure Windows system queries (no project files needed), pass syncWorkspace=false. For dangerous/privileged Windows commands, always pass reason explaining why the operation is required so UAC approval can be presented to the user. Use artifactDestination (auto/device/server/both) to avoid storing client-specific deliverables on both sides. Never claim a missing toolchain or offline device is available.'
        }

    def _recent_jobs(self, sid, limit=5):
        with self.lock:
            items = [
                {
                    'id': j['id'],
                    'state': j['state'],
                    'command': j['command'][:160],
                    'result': j.get('result'),
                    'error': j.get('error'),
                }
                for j in self.jobs.values()
                if j.get('sessionID') == sid and j.get('state') in ('completed', 'completed_after_disconnect', 'failed')
            ]
        return items[-limit:]

    def _probe_device(self, device_id, wait_seconds=5.0):
        """Real-time liveness probe: active long-poll waiters pass immediately; otherwise wait for next poll ACK."""
        now = time.monotonic()
        with self.lock:
            waiter = self.waiters.get(device_id)
            if waiter is not None and not waiter.get('superseded'):
                return True
            latest = max((d['seen'] for (_, did), d in self.devices.items() if did == device_id), default=0.0)
            if now - latest <= self.PROBE_FRESH_SECONDS:
                return True
            nonce = secrets.token_urlsafe(12)
            ev = threading.Event()
            self.probes[device_id] = {'nonce': nonce, 'event': ev, 'acked': False}
        ev.wait(wait_seconds)
        with self.lock:
            entry = self.probes.pop(device_id, None)
            if entry and entry.get('acked'):
                return True
            waiter = self.waiters.get(device_id)
            if waiter is not None and not waiter.get('superseded'):
                return True
            latest_after = max((d['seen'] for (_, did), d in self.devices.items() if did == device_id), default=0.0)
            return (time.monotonic() - latest_after) < self.DEVICE_TTL

    def tool(self,token,operation,args):
        with self.lock: context=self.contexts.get(token)
        if not context:raise HybridError('Expired AI turn')
        sid,review_token,_=context
        if operation=='inspect':return self.inspect(sid)
        if operation!='build':raise HybridError('Unknown build operation')
        command=args.get('command'); artifacts=args.get('artifacts',[]); subdir=args.get('subdirectory','.')
        reason=args.get('reason','')
        target_platform=args.get('platform')
        sync_workspace=bool(args.get('syncWorkspace', True))
        artifact_dest=args.get('artifactDestination', 'auto')
        if artifact_dest not in ('auto', 'device', 'server', 'both'):
            artifact_dest = 'auto'
        if not isinstance(command,str) or not command.strip() or len(command.encode())>16000:raise HybridError('Invalid build command')
        if not isinstance(artifacts,list) or len(artifacts)>7:raise HybridError('At most 7 artifact paths')
        for p in [subdir]+artifacts:
            if not isinstance(p,str) or not p or p.startswith(('/', '~')) or '\\' in p or '..' in Path(p).parts or '\0' in p:raise HybridError('Paths must be project-relative without parent traversal')
        devices=self.inspect(sid)['devices']
        if target_platform in ('windows','macos'):
            matched = [d for d in devices if d.get('platform')==target_platform]
            if matched: devices = matched
        if not devices:raise HybridError('No online Mac or Windows PC for this conversation. Open the client app and enable AI builds; do not substitute a server build for a native target.')
        chosen=devices[0]
        device=chosen['deviceID']
        platform_label='Windows PC' if chosen.get('platform')=='windows' else 'Mac'
        if not self._probe_device(device):
            raise HybridError(f'{platform_label} 实时探测未响应，设备可能已休眠或断网，请检查客户端连接后重试。')
        uac_approved=False
        uac_risks=[]
        if chosen.get('platform')=='windows':
            uac_risks=classify_windows_danger(command)
            if uac_risks:
                clean_reason = reason.strip() if isinstance(reason, str) else ''
                if not clean_reason:
                    raise HybridError(
                        '检测到 Windows 高危/系统级操作（' + '、'.join(uac_risks) +
                        '）。请重新调用并在 reason 参数中向用户说明执行此操作的具体理由，以触发 UAC 审批。'
                    )
                if self.gateway.review is None or not review_token:
                    raise HybridError('当前会话未启用 UAC 审批通道，已拒绝 Windows 高危操作。')
                reply = self.gateway.review.wait_uac(review_token, command, clean_reason, uac_risks, platform='windows')
                decision = reply.get('decision') if isinstance(reply, dict) else reply
                if decision != 'allow':
                    raise HybridError('用户拒绝了此次 Windows UAC 危险操作审批。')
                uac_approved=True
        with self.lock:
            if token not in self.contexts:raise HybridError('AI turn ended')
            if any(j['deviceID']==device and j['state'] in ('queued','running') for j in self.jobs.values()):raise HybridError(f'{platform_label} busy; wait for the existing build')
            if len(self.jobs)>200:
                self.jobs={k:j for k,j in self.jobs.items() if j['state'] in ('queued','running')}
            jid=str(uuid.uuid4())
            job={
                'id':jid,'sessionID':sid,'deviceID':device,'command':command,'subdirectory':subdir,
                'artifacts':artifacts,'syncWorkspace':sync_workspace,'artifactDestination':artifact_dest,
                'uacApproved':uac_approved,'uacReason':reason.strip() if isinstance(reason,str) else '','uacRisks':uac_risks,
                'state':'queued','deadline':time.time()+self.timeout,'_token':token,'_lease':time.monotonic()+self.lease
            }
            self.jobs[jid]=job
            waiter = self.waiters.get(device)
            if waiter is not None:
                waiter['event'].set()
        while True:
            with self.lock:
                if job['state'] not in ('queued','running'):return {k:v for k,v in job.items() if not k.startswith('_')}
                if time.time()>job['deadline'] or time.monotonic()>job['_lease']:
                    job.update(state='failed',error=f'{platform_label} disconnected or timed out; execution may have started. Not retried.');continue
            time.sleep(.2)

    def _touch_and_claim(self, device, body=None):
        """Must be called under self.lock. Refreshes device heartbeat, acks probes, and claims a queued job if present."""
        now = time.monotonic()
        if isinstance(body, dict) and (body.get('platform'), body.get('architecture')) in self.ALLOWED_PLATFORMS:
            tools = body.get('tools', [])
            if isinstance(tools, list) and len(tools) <= 24 and all(t in self.ALLOWED_TOOLS for t in tools):
                try:
                    uuid.UUID(device)
                    self.devices[('*', device)] = {
                        'deviceID': device, 'platform': body.get('platform'), 'architecture': body.get('architecture'),
                        'tools': tools, 'elevated': bool(body.get('elevated', False)),
                        'scpAvailable': bool(body.get('scpAvailable', False)), 'seen': now
                    }
                except (ValueError, TypeError, AttributeError):
                    pass
        for (sid, did), d in self.devices.items():
            if did == device:
                d['seen'] = now
        probe = self.probes.get(device)
        if probe is not None:
            probe['acked'] = True
            probe['event'].set()
        for j in self.jobs.values():
            if j['deviceID'] == device and j['state'] == 'queued':
                if now > j['_lease'] or time.time() > j['deadline']:
                    j.update(state='failed', error='Dispatch expired')
                    continue
                j.update(state='running', _nonce=secrets.token_urlsafe(24), _lease=now + self.lease)
                return {'job': {k: v for k, v in j.items() if not k.startswith('_')}, 'lease': j['_nonce'], 'accountProfile': self.gateway.account_profile}
        return None

    def poll(self, device, body=None, wait_seconds=0.0):
        try:
            wait = float(wait_seconds or (body.get('waitSeconds', 0.0) if isinstance(body, dict) else 0.0))
        except (TypeError, ValueError):
            wait = 0.0
        wait = max(0.0, min(wait, self.MAX_LONG_POLL_SECONDS))

        with self.lock:
            claimed = self._touch_and_claim(device, body)
            if claimed is not None:
                return claimed
            if wait <= 0.0 or self._closed:
                return {'job': None, 'accountProfile': self.gateway.account_profile}
            prev = self.waiters.get(device)
            if prev is not None:
                prev['superseded'] = True
                prev['event'].set()
            waiter = {'event': threading.Event(), 'superseded': False}
            self.waiters[device] = waiter

        deadline = time.monotonic() + wait
        try:
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0.0:
                    break
                waiter['event'].wait(min(5.0, remaining))
                with self.lock:
                    if self._closed or waiter['superseded']:
                        break
                    waiter['event'].clear()
                    claimed = self._touch_and_claim(device, None)
                    if claimed is not None:
                        return claimed
        finally:
            with self.lock:
                if self.waiters.get(device) is waiter:
                    del self.waiters[device]
                if not waiter['superseded']:
                    now = time.monotonic()
                    for (_, did), d in self.devices.items():
                        if did == device:
                            d['seen'] = now
        return {'job': None, 'accountProfile': self.gateway.account_profile}

    def authorize_snapshot(self,sid,jid,nonce):
        with self.lock:
            j=self.jobs.get(jid)
            if not j or j['sessionID']!=sid or j['state']!='running' or not secrets.compare_digest(nonce,j.get('_nonce','')) or time.monotonic()>j['_lease']:raise HybridError('Snapshot lease invalid')
            j['_lease']=time.monotonic()+self.lease
            return j['subdirectory']

    def update(self,jid,body):
        with self.lock:
            j=self.jobs.get(jid)
            if not j or not secrets.compare_digest(str(body.get('lease','')),j.get('_nonce','')):
                raise HybridError('Build lease expired; stop local process')
            # Allow late result delivery even if the job timed out during a temporary disconnect!
            if body.get('complete') and j['state'] in ('running', 'failed', 'completed_after_disconnect'):
                result=body.get('result',{})
                if not isinstance(result,dict) or len(json.dumps(result).encode())>180000:raise HybridError('Invalid build result')
                attachments=result.get('attachments',[])
                if not isinstance(attachments,list) or len(attachments)>8:raise HybridError('Invalid artifacts')
                for a in attachments:self.gateway.attachment(j['sessionID'],a)
                new_state = 'completed' if j['state'] == 'running' else 'completed_after_disconnect'
                j.update(state=new_state,result=result,error='')
                if attachments and j.get('artifacts'):
                    with self.gateway.lock:
                        session=self.gateway.get(j['sessionID'])
                        if session.get('messages') and session['messages'][-1]['role']=='assistant':
                            message=session['messages'][-1]
                            infos=[self.gateway.attachment_info(self.gateway.attachment(j['sessionID'],a)) for a in attachments]
                            user_artifacts=[
                                info for info in infos
                                if not info.get('name','').lower().endswith(('.log','.txt'))
                                and not info.get('name','').startswith('build-')
                            ]
                            if user_artifacts:
                                message.setdefault('attachments',[]).extend(user_artifacts)
                                self.gateway.save(session)
                return {'active':True,'recovered':new_state=='completed_after_disconnect','accountProfile':self.gateway.account_profile}
            if j['state']!='running':
                raise HybridError('Build lease expired; stop local process')
            if time.monotonic()>j['_lease'] or time.time()>j['deadline']:
                j.update(state='failed',error='Build lease expired')
                raise HybridError('Build lease expired; stop local process')
            j['_lease']=time.monotonic()+self.lease
            return {'active':True,'accountProfile':self.gateway.account_profile}

    def close(self):
        with self.lock:
            self._closed = True
            tokens = list(self.contexts)
            for waiter in self.waiters.values():
                waiter['superseded'] = True
                waiter['event'].set()
        for t in tokens: self.finish(t)
        self.server.shutdown(); self.server.server_close(); self.directory.cleanup()
