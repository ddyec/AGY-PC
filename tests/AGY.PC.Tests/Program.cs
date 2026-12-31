using System.Net;
using System.Text;
using System.Text.Json;
using AGY.PC.Core;

static class Program {
    static int passed;
    static readonly string Sid="11111111-1111-4111-8111-111111111111";
    static readonly Credentials Creds=Credentials.Validate("https://example.test",new string('k',48));
    static void Assert(bool value,string description){if(!value)throw new Exception(description);}
    static void Test(string name,Action action){action();Console.WriteLine("PASS "+name);passed++;}
    static async Task Test(string name,Func<Task> action){await action();Console.WriteLine("PASS "+name);passed++;}
    static async Task Throws<T>(Func<Task> action) where T:Exception{try{await action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
    static void Throws<T>(Action action) where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
    static async Task Main(string[] args) {
        if(args.Length==2 && args[0]=="--live-readonly-key-file") {
            var sw=System.Diagnostics.Stopwatch.StartNew();
            var credentials=Credentials.Validate("https://agy.yectech.uk",File.ReadAllText(args[1]).Trim());
            using var api=new GatewayClient(credentials, network: new(true, "Custom", false, "https://edge.1molchuan.top/linuxdo"));
            var t0=sw.ElapsedMilliseconds;
            var status=await api.JsonAsync<GatewayStatus>("status");
            var t1=sw.ElapsedMilliseconds;
            var models=await api.JsonAsync<ModelReply>("models");
            var t2=sw.ElapsedMilliseconds;
            var sessions=await api.JsonAsync<SessionsReply>("sessions");
            var t3=sw.ElapsedMilliseconds;
            var bigSession=await api.JsonAsync<Session>("sessions/889032f1-1b14-4ed7-b9bf-868aecc0f73c");
            var t4=sw.ElapsedMilliseconds;
            var files=await api.JsonAsync<FileListing>("workspace");
            var t5=sw.ElapsedMilliseconds;
            var limits=await api.JsonAsync<LimitReply>("limits");
            var t6=sw.ElapsedMilliseconds;
            Console.WriteLine($"Live timings (via https://edge.1molchuan.top/linuxdo with SystemFallback=false): status={t1-t0}ms; models={t2-t1}ms; sessions={t3-t2}ms; bigSession({bigSession.Messages?.Length} msgs)={t4-t3}ms; workspace={t5-t4}ms; limits={t6-t5}ms");
            Console.WriteLine($"Live read-only: status OK; models={models.Models.Length}; families={models.Families.Length}; quotaGroups={limits.Groups.Length}; fileBrowser={status.Capabilities.FileBrowser}; entries={files.Entries.Length}");
            return;
        }
        Test("HTTPS credentials reject alternate origins/paths and header injection",()=>{
            foreach(var url in new[]{"http://example.test","https://name:pass@example.test","https://example.test/v1","https://example.test/?key=x"})Throws<InvalidOperationException>(()=>Credentials.Validate(url,new string('k',48)));
            Throws<InvalidOperationException>(()=>Credentials.Validate("https://example.test",new string('k',48)+"\n"));Assert(Creds.Address=="https://example.test","canonical origin");
        });
        Test("Windows filenames and relative whole-folder labels",()=>{
            Assert(FileRules.SafeName("../../CON.txt")=="_CON.txt","reserved file");Assert(FileRules.SafeName("中文 合同.pdf")=="中文 合同.pdf","Unicode");
            Assert(FileRules.Label("workspace","项目","src",true)=="项目/src/","folder");Assert(FileRules.Label("uploads","","图片.png",false)=="上传/图片.png","upload label");
            Assert(!FileRules.Within("/work-other","/work")&&!FileRules.Within("/work/../etc","/work"),"boundaries");
        });
        Test("Model/effort and workspace defaults validate against live catalog",()=>{
            var family=new ModelFamily("gemini","Gemini",[new("gemini-low","low"),new("gemini-high","high")],["low","high"],"low");
            var settings=new TaskSettings("gemini","high","turbo","accept-edits","/work/project");Assert(settings.Validate([family],["/work"],"gemini-low")==settings,"retained");
            var fallback=(settings with{Model="removed",Effort="max",Workspace="/work-other",ApprovalMode="bad"}).Validate([family],["/work"],"gemini-low");Assert(fallback.Model=="gemini"&&fallback.Effort=="low"&&fallback.Workspace=="/work"&&fallback.ApprovalMode=="review","fallback");
        });
        Test("Durable encrypted envelope roundtrip preserves pending send and account scopes",()=>{
            var folder=Path.Combine(Path.GetTempPath(),"agy-pc-test-"+Guid.NewGuid());Directory.CreateDirectory(folder);
            try{
                byte[] Protect(byte[] bytes)=>bytes.Select(b=>(byte)(b^0xA5)).ToArray();var path=Path.Combine(folder,"state.bin");var store=new ProtectedStateStore(path,Protect,Protect);
                var state=new AppState{Connection=Creds};state.Profiles["origin#A"]=new(){Pending=new(Sid,Guid.NewGuid().ToString(),"不要重复发送",[],[new("/work/目录","目录/",true)])};store.Save(state);
                Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(Creds.Token),"not plaintext");var restored=store.Load();Assert(restored.Profiles["origin#A"].Pending?.Text=="不要重复发送"&&!restored.Profiles.ContainsKey("origin#B"),"scoped pending");
                var before=File.ReadAllBytes(path);var failing=new ProtectedStateStore(path,_=>throw new IOException("failure"),Protect);Throws<IOException>(()=>failing.Save(new()));Assert(before.SequenceEqual(File.ReadAllBytes(path)),"failed save preserves old");File.WriteAllText(path,"broken");Throws<InvalidDataException>(()=>store.Load());
            }finally{Directory.Delete(folder,true);}
        });
        await Test("SSE preserves UTF-8, CRLF, comments and multi-data boundaries",async()=>{
            var data=Encoding.UTF8.GetBytes(": ping\r\ndata: 中文\r\ndata: second\r\n\r\ndata: third\n\n");var results=new List<string>();await foreach(var value in Sse.ReadAsync(new MemoryStream(data)))results.Add(value);Assert(results.SequenceEqual(new[]{"中文\nsecond","third"}),"SSE framing");
        });
        await Test("SSE rejects incomplete event rather than dispatching partial snapshot",async()=>{
            var results=new List<string>();await foreach(var value in Sse.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes("data: partial"))))results.Add(value);Assert(results.Count==0,"partial");
        });
        await Test("Gateway request authorization and JSON reference escaping",async()=>{
            var handler=new Fake();using var api=new GatewayClient(Creds,handler);await api.JsonAsync<GatewayStatus>("status");Assert(handler.LastAuthorization=="Bearer "+Creds.Token,"auth");
            await api.JsonAsync<Session>($"sessions/{Sid}/messages",HttpMethod.Post,new{text="inspect",requestID=Guid.NewGuid().ToString(),references=new[]{"/work/中文 空格\nquote\""}});Assert(handler.LastBody!.Contains("references"),"refs");
        });
        await Test("502 and redirects are errors, not HTML JSON or alternate-origin retries",async()=>{
            var fake=new Fake{Error=502};using var api=new GatewayClient(Creds,fake);await Throws<GatewayException>(()=>api.JsonAsync<GatewayStatus>("status"));fake.Error=302;await Throws<GatewayException>(()=>api.JsonAsync<GatewayStatus>("status"));Assert(fake.Calls==2,"no redirect retry");
        });
        await Test("Binary download is exact; failure leaves original destination",async()=>{
            var fake=new Fake();using var api=new GatewayClient(Creds,fake);var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".bin");
            try{await api.DownloadAsync(Sid,"/work/中文.bin",path);Assert(File.ReadAllBytes(path).SequenceEqual(Fake.Binary),"binary");fake.Error=403;await Throws<GatewayException>(()=>api.DownloadAsync(Sid,"/etc/passwd",path));Assert(File.ReadAllBytes(path).SequenceEqual(Fake.Binary),"preserve original");}finally{File.Delete(path);}
        });
        await Test("Upload preserves original filename and bytes; oversized files never leave the client",async()=>{
            var folder=Path.Combine(Path.GetTempPath(),"agy-upload-"+Guid.NewGuid());Directory.CreateDirectory(folder);var local=Path.Combine(folder,"中文 空格.png");
            try{File.WriteAllBytes(local,Fake.Binary);var fake=new Fake();using var api=new GatewayClient(Creds,fake);var attachment=await api.UploadAsync(Sid,local);Assert(attachment.Name=="中文 空格.png"&&fake.UploadBytes!.SequenceEqual(Fake.Binary),"upload exact");
                using(var file=new FileStream(local,FileMode.Open,FileAccess.Write)){file.SetLength(FileRules.MaxFile+1);}var calls=fake.Calls;await Throws<InvalidOperationException>(()=>api.UploadAsync(Sid,local));Assert(fake.Calls==calls,"oversize not sent");
            }finally{Directory.Delete(folder,true);}
        });
        await Test("Approval validates session ownership and sends one explicit decision",async()=>{
            var fake=new Fake();using var work=new Workspace(new MemoryStore(),_=>new(Creds,fake));await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
            var request=new Approval(Guid.NewGuid().ToString(),Sid,"read_file",JsonSerializer.SerializeToElement(new{path="/work/file"}),0,9999999999);
            await Throws<InvalidOperationException>(()=>work.AnswerAsync(request with{SessionID=Guid.NewGuid().ToString()},true));await work.AnswerAsync(request,false);Assert(fake.LastBody!.Contains("deny"),"explicit deny");
        });
        await Test("Settings survive restart; another server/account does not inherit Turbo",async()=>{
            var store=new MemoryStore();var handler=new Fake();using(var work=new Workspace(store,_=>new(Creds,handler))){await work.ConnectAsync(Creds);await work.ConfigureAsync(new("gemini","high","turbo","accept-edits","/work/project"));work.SetPresentation("结论优先");}
            using(var work=new Workspace(store,_=>new(Creds,new Fake()))){await work.ConnectAsync(Creds);Assert(work.Settings.ApprovalMode=="turbo"&&work.Settings.Effort=="high"&&work.Settings.Workspace=="/work/project"&&work.Presentation=="结论优先","remembered");}
            using(var work=new Workspace(store,_=>new(Creds,new Fake{Profile="B"}))){await work.ConnectAsync(Creds);Assert(work.Settings.ApprovalMode=="review","new account safe default");}
        });
        await Test("Selecting old history never rewrites new-conversation preferences",async()=>{
            var store=new MemoryStore();using var work=new Workspace(store,_=>new(Creds,new Fake()));await work.ConnectAsync(Creds);await work.ConfigureAsync(new("gemini","high","turbo","accept-edits","/work/project"));await work.SelectAsync(Sid);Assert(work.Settings.ApprovalMode=="review","old session");work.NewConversation();Assert(work.Settings.ApprovalMode=="turbo"&&work.Settings.Effort=="high","new conversation prefs");
        });
        await Test("Unmodified defaults never inherit permissions from a historical session",async()=>{
            using var work=new Workspace(new MemoryStore(),_=>new(Creds,new Fake{OldTurbo=true}));await work.ConnectAsync(Creds);await work.SelectAsync(Sid);Assert(work.Settings.ApprovalMode=="turbo","historical config");work.NewConversation();Assert(work.Settings.ApprovalMode=="review"&&work.Settings.Mode=="plan","fresh defaults");
        });
        await Test("Whole-folder reference persists as one path, not expanded contents",async()=>{
            var store=new MemoryStore();var fake=new Fake();using var work=new Workspace(store,_=>new(Creds,fake));await work.ConnectAsync(Creds);work.AddReference(new("/work/project","project/",true));await work.SendAsync();Assert(fake.Submissions==1&&fake.LastReferences.SequenceEqual(new[]{"/work/project"}),"folder path");Assert(work.Pending is null&&work.Draft.References.Length==0,"reconciled");
        });
        await Test("Lost response after admission reconciles immediately without resending",async()=>{
            var store=new MemoryStore();var fake=new Fake{LoseAfterAdmission=true};using(var work=new Workspace(store,_=>new(Creds,fake))){await work.ConnectAsync(Creds);work.UpdateDraft("do once");await work.SendAsync();Assert(work.Pending is null&&fake.Submissions==1,"reconciled immediately without resend");}
            using(var work=new Workspace(store,_=>new(Creds,fake))){await work.ConnectAsync(Creds);Assert(work.Pending is null&&fake.Submissions==1,"no automatic resubmit");}
        });
        await Test("Unadmitted send retries same request ID only on explicit action",async()=>{
            var store=new MemoryStore();var fake=new Fake{LoseBeforeAdmission=true};using var work=new Workspace(store,_=>new(Creds,fake));await work.ConnectAsync(Creds);work.UpdateDraft("do once");await Throws<HttpRequestException>(work.SendAsync);var id=work.Pending!.RequestID;fake.LoseBeforeAdmission=false;await work.SubmitPendingAsync();Assert(fake.LastRequestID==id&&fake.Submissions==1&&work.Pending is null,"same ID");
        });
        await Test("Persistence failure prevents sending even on retry",async()=>{
            var store=new MemoryStore();var fake=new Fake();using var work=new Workspace(store,_=>new(Creds,fake));await work.ConnectAsync(Creds);work.UpdateDraft("don't lose ID");await work.EnsureSessionAsync();store.Fail=true;await Throws<IOException>(work.SendAsync);await Throws<IOException>(work.SubmitPendingAsync);Assert(fake.Submissions==0,"nothing sent");
        });
        await Test("Profile changes block mutation and never forward pending to new account",async()=>{
            var fake=new Fake();using var work=new Workspace(new MemoryStore(),_=>new(Creds,fake));await work.ConnectAsync(Creds);work.UpdateDraft("secret task");fake.Profile="different";await Throws<InvalidOperationException>(work.SendAsync);Assert(fake.Submissions==0&&!work.Connected,"blocked");
        });
        Test("Project snapshots extract into fresh folders and preserve Unicode bytes",()=>{
            var directory=Path.Combine(Path.GetTempPath(),"agy-snapshot-"+Guid.NewGuid());Directory.CreateDirectory(directory);
            try{var zip=Path.Combine(directory,"source.zip");using(var archive=System.IO.Compression.ZipFile.Open(zip,System.IO.Compression.ZipArchiveMode.Create)){var item=archive.CreateEntry("项目/中文 空格.bin");using var file=item.Open();file.Write(Fake.Binary);}
                var target=Path.Combine(directory,"target");HybridBuild.ExtractSnapshot(zip,target);Assert(File.ReadAllBytes(Path.Combine(target,"项目/中文 空格.bin")).SequenceEqual(Fake.Binary),"snapshot bytes");Throws<InvalidOperationException>(()=>HybridBuild.ExtractSnapshot(zip,target));
            }finally{Directory.Delete(directory,true);}
        });
        Test("Snapshot extraction refuses traversal, symlinks, case conflicts and device files",()=>{
            foreach(var names in new[]{new[]{"../escape"},new[]{"CON.txt"},new[]{"a.txt","A.txt"},new[]{"link"}}){
                var directory=Path.Combine(Path.GetTempPath(),"agy-hostile-"+Guid.NewGuid());Directory.CreateDirectory(directory);
                try{var zip=Path.Combine(directory,"source.zip");using(var archive=System.IO.Compression.ZipFile.Open(zip,System.IO.Compression.ZipArchiveMode.Create)){foreach(var name in names){var entry=archive.CreateEntry(name);if(name=="link")entry.ExternalAttributes=unchecked((int)0xA1FF0000);using var file=entry.Open();file.WriteByte(1);}}
                    Throws<InvalidDataException>(()=>HybridBuild.ExtractSnapshot(zip,Path.Combine(directory,"target")));Assert(!File.Exists(Path.Combine(directory,"escape")),"no escape");
                }finally{Directory.Delete(directory,true);}
            }
        });
        Test("Hybrid targets cannot silently execute Windows or server commands on ARM Linux",()=>{
            Throws<InvalidOperationException>(()=>HybridBuild.Prepare(new(BuildTarget.Server,"/work","npm run build")));
            if(!OperatingSystem.IsWindows())Throws<PlatformNotSupportedException>(()=>HybridBuild.Prepare(new(BuildTarget.Windows,"/work","dotnet build")));
            else{var plan=HybridBuild.Prepare(new(BuildTarget.WslLinuxX64,"/home/user/project","make","Ubuntu"));Assert(plan.FileName=="wsl.exe"&&plan.ArgumentList.Last().Contains("x86_64")&&plan.ArgumentList.Contains("Ubuntu"),"WSL target and architecture guard");}
        });
        Test("Startup preflight detects missing PRI, XBF and framework resources",()=>{
            var folder=Path.Combine(Path.GetTempPath(),"agy-startup-"+Guid.NewGuid());Directory.CreateDirectory(folder);
            try{Assert(StartupChecks.MissingFiles(folder).Contains("App.xbf"),"XBF absent");
                foreach(var relative in StartupChecks.RequiredFiles){var path=Path.Combine(folder,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,[1]);}
                Assert(StartupChecks.MissingFiles(folder).Length==0,"complete payload");File.Delete(Path.Combine(folder,"AGY-PC.pri"));Assert(StartupChecks.MissingFiles(folder).SequenceEqual(new[]{"AGY-PC.pri"}),"PRI specifically detected");
            }finally{Directory.Delete(folder,true);}
        });
        Test("Native Windows crash exit codes retain their original hexadecimal identity",()=>{
            var result=StartupChecks.ExitDescription(-1073741189);Assert(result.Contains("0xC000027B")&&result.Contains("原始异常"),"stowed exception is not misdiagnosed as compilation");
        });
        Test("DoH preferences persist before login; old state receives safe defaults",()=>{
            var store=new MemoryStore();using(var workspace=new Workspace(store))workspace.SetNetwork(new(false,"Google",false));
            using var restored=new Workspace(store);Assert(restored.Network==new NetworkSettings(false,"Google",false),"network persisted before profile");
            var old=JsonSerializer.Deserialize<AppState>("{}",Wire.Json)!;Assert(old.Network.UseDoh&&old.Network.SystemFallback,"migration defaults");
            Throws<InvalidOperationException>(()=>new NetworkSettings(Provider:"untrusted").Validate());
        });
        await Test("DoH queries A and AAAA without credentials, caches and preserves Unicode domains",async()=>{
            var fake=new DnsFake();using var resolver=new DohResolver(new("https://dns.example.test/query"),fake);
            var first=await resolver.ResolveAsync("例子.test");var second=await resolver.ResolveAsync("例子.test");
            Assert(first.Length==2&&second.Length==2&&fake.Calls==2,"dual stack cached");Assert(fake.SafeRequests&&fake.LastQuery!.Contains("xn--"),"no auth, IDN encoded");
        });
        await Test("DoH accepts one available family but refuses NXDOMAIN, empty and malformed data",async()=>{
            var fake=new DnsFake{FailV6=true};using(var resolver=new DohResolver(new("https://dns.example.test/query"),fake))Assert((await resolver.ResolveAsync("example.test")).Length==1,"IPv4 works without IPv6");
            foreach(var body in new[]{"{\"Status\":3}","{\"Status\":0,\"Answer\":[]}","invalid","{\"Status\":0,\"TC\":true}","{\"Status\":0,\"Answer\":[{\"type\":1,\"TTL\":60,\"data\":\"not-an-IP\"}]}",new string('x',65537)}){
                using var resolver=new DohResolver(new("https://dns.example.test/query"),new DnsFake{Body=body});await Throws<IOException>(()=>resolver.ResolveAsync("example.test"));
            }
        });
        await Test("DoH zero TTL does not cache; cancellation does not trigger fallback",async()=>{
            var fake=new DnsFake{Ttl=0};using var resolver=new DohResolver(new("https://dns.example.test/query"),fake);await resolver.ResolveAsync("example.test");await resolver.ResolveAsync("example.test");Assert(fake.Calls==4,"TTL zero queried again");
            using var cancel=new CancellationTokenSource();cancel.Cancel();await Throws<OperationCanceledException>(()=>resolver.ResolveAsync("other.test",cancel.Token));
        });
        Test("Proxy routing retains proxy DNS, including bypass rules",()=>{
            var destination=new Uri("https://gateway.test");Assert(!NetworkTransport.UsesProxy(destination,new WebProxy()),"direct");
            Assert(NetworkTransport.UsesProxy(destination,new WebProxy("http://proxy.test:8080")),"proxy owns lookup");
            var bypass=new WebProxy("http://proxy.test:8080"){BypassList=["gateway\\.test"]};Assert(!NetworkTransport.UsesProxy(destination,bypass),"proxy bypass direct");
        });
        await Test("Real DoH socket connection retains HTTP host and keeps bearer out of DNS",async()=>{
            var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);listener.Start();
            try{
                var port=((IPEndPoint)listener.LocalEndpoint).Port;var uri=new Uri($"http://gateway.test:{port}/v1/status");var fake=new DnsFake{Loopback=true};
                using var client=new HttpClient(NetworkTransport.Create(uri,new(SystemFallback:false),fake,new WebProxy())){Timeout=TimeSpan.FromSeconds(5)};
                var server=Task.Run(async()=>{using var connection=await listener.AcceptTcpClientAsync();using var stream=connection.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);var lines=new List<string>();string? line;while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync()))lines.Add(line);await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"));return string.Join("\n",lines);});
                using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.Authorization=new("Bearer","gateway-only-secret");using var response=await client.SendAsync(request);
                var headers=await server;Assert(response.IsSuccessStatusCode&&headers.Contains($"Host: gateway.test:{port}")&&headers.Contains("Bearer gateway-only-secret"),"original host and auth reach gateway");Assert(fake.Calls==2&&fake.SafeRequests,"DoH isolated");
            }finally{listener.Stop();}
        });
        await Test("DoH HTTPS retains original SNI and refuses an untrusted server certificate",async()=>{
            using var rsa=System.Security.Cryptography.RSA.Create(2048);
            var certificateRequest=new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=gateway.test",rsa,System.Security.Cryptography.HashAlgorithmName.SHA256,System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            var names=new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();names.AddDnsName("gateway.test");certificateRequest.CertificateExtensions.Add(names.Build());
            using var certificate=certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
            var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);listener.Start();string? sni=null;
            try{
                var port=((IPEndPoint)listener.LocalEndpoint).Port;var uri=new Uri($"https://gateway.test:{port}/v1/status");
                var server=Task.Run(async()=>{using var connection=await listener.AcceptTcpClientAsync();using var ssl=new System.Net.Security.SslStream(connection.GetStream());try{await ssl.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions{ServerCertificateSelectionCallback=(_,name)=>{sni=name;return certificate;}});}catch(Exception e)when(e is System.Security.Authentication.AuthenticationException or IOException){} });
                using var client=new HttpClient(NetworkTransport.Create(uri,new(SystemFallback:false),new DnsFake{Loopback=true},new WebProxy())){Timeout=TimeSpan.FromSeconds(5)};
                await Throws<HttpRequestException>(()=>client.GetAsync(uri));await server.WaitAsync(TimeSpan.FromSeconds(5));Assert(sni=="gateway.test","TLS SNI remains original domain; no trust bypass");
            }finally{listener.Stop();}
        });
        await Test("HTTPS proxy receives the original CONNECT hostname without a DoH lookup",async()=>{
            var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);listener.Start();
            try{
                var port=((IPEndPoint)listener.LocalEndpoint).Port;var uri=new Uri("https://gateway.test/v1/status");var dns=new DnsFake();
                var server=Task.Run(async()=>{using var connection=await listener.AcceptTcpClientAsync();using var stream=connection.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);var lines=new List<string>();string? line;while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync()))lines.Add(line);await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));return string.Join("\n",lines);});
                using var client=new HttpClient(NetworkTransport.Create(uri,new(SystemFallback:false),dns,new WebProxy($"http://127.0.0.1:{port}"))){Timeout=TimeSpan.FromSeconds(5)};
                await Throws<HttpRequestException>(()=>client.GetAsync(uri));var headers=await server.WaitAsync(TimeSpan.FromSeconds(5));Assert(headers.StartsWith("CONNECT gateway.test:443 ")&&dns.Calls==0,"proxy owns destination DNS");
            }finally{listener.Stop();}
        });
        Test("Quota limits deserialize remaining_fraction and reset_time and localize titles",()=>{
            var json="{\"fetchedAt\":1730000000,\"source\":\"agy_usage_json\",\"groups\":[{\"name\":\"Gemini Models\",\"description\":\"Quota usage is shared across all Gemini models\",\"buckets\":[{\"id\":\"gemini-weekly\",\"name\":\"Weekly Limit Remaining\",\"window\":\"weekly\",\"remaining_fraction\":0.9655538,\"reset_time\":\"2026-11-05T12:40:20Z\"},{\"id\":\"gemini-5h\",\"name\":\"Five Hour Limit Remaining\",\"window\":\"5h\",\"remaining_fraction\":1.0,\"reset_time\":\"2026-10-31T17:40:20Z\"}]}]}";
            var reply=JsonSerializer.Deserialize<LimitReply>(json,Wire.Json)!;
            var group=reply.Groups[0];
            Assert(group.DisplayName=="Gemini 系列模型"&&group.Buckets.Length==2,"group parsed");
            Assert(group.Buckets[0].EffectiveRemaining is >0.96 and <0.97 && group.Buckets[0].EffectiveReset=="2026-11-05T12:40:20Z" && group.Buckets[0].DisplayTitle=="每周可用额度","weekly bucket");
            Assert(group.Buckets[1].EffectiveRemaining==1.0 && group.Buckets[1].DisplayTitle=="5 小时可用额度","5h bucket");
        });
        Test("Display text cleaning strips U+FFFC object replacement characters",()=>{
            var s=new Session(Sid,"http://github.com/ddyec/AGY-PC \uFFFC\uFFFC修一下","/work","gemini-low","plan",0,false,"","",1,[],"gemini","low","review",[]);
            Assert(!s.DisplayName.Contains('\uFFFC')&&s.ToString()=="http://github.com/ddyec/AGY-PC 修一下","cleaned session title");
        });
        await Test("Conversation queue holds follow-up messages while running and drains in order",async()=>{
            var store=new MemoryStore();var fake=new Fake{StartRunning=true,RunOnSubmit=true};
            using var work=new Workspace(store,_=>new(Creds,fake));
            await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
            Assert(work.Selected!.Running,"initially running");
            work.UpdateDraft("第一条排队指令");await work.EnqueueAsync();
            work.UpdateDraft("第二条排队指令");await work.EnqueueAsync();
            Assert(work.Queue.Count==2&&work.Draft.Text==""&&fake.Submissions==0,"queued while running");
            var secondId=work.Queue[1].Id;work.EditQueued(secondId);
            Assert(work.Queue.Count==1&&work.Draft.Text=="第二条排队指令","edit pops back to draft");
            await work.EnqueueAsync();Assert(work.Queue.Count==2,"re-queued");
            fake.SetRunning(false);await work.SelectAsync(Sid);
            await work.DrainQueueAsync();
            Assert(fake.Submissions==1&&work.Queue.Count==1,"first queued drained");
        });
        await Test("Immediate steer stops active run and dispatches guiding message immediately",async()=>{
            var store=new MemoryStore();var fake=new Fake{StartRunning=true};
            using var work=new Workspace(store,_=>new(Creds,fake));
            await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
            Assert(work.Selected!.Running,"running before steer");
            work.UpdateDraft("立即改变方向：直接修改 UI");
            await work.SteerNowAsync();
            Assert(fake.Stops==1&&fake.Submissions==1&&work.Pending is null&&work.Draft.Text=="","stopped and steered in one step");
        });
        await Test("Catalog model selection, workspace path, custom DoH URL, FlClash proxy and custom skills persist across restarts",async()=>{
            var store=new MemoryStore();var fake=new Fake();
            using(var work=new Workspace(store,_=>new(Creds,fake))){
                work.SetNetwork(new(true,"Custom",true,"https://edge.1molchuan.top/linuxdo","http://127.0.0.1:7890"));
                await work.ConnectAsync(Creds);
                Assert(work.Presentation=="步骤摘要"&&FileRules.PresentationLabel(work.Presentation)=="思考与执行","default presentation is interleaved thinking and execution");
                await work.ConfigureAsync(new("gemini","high","turbo","accept-edits","subproject/app"));
                Assert(work.Settings.Model=="gemini"&&work.Settings.Effort=="high"&&work.Settings.Workspace=="/work/subproject/app","catalog model and relative workspace normalized");
                work.SaveCustomSkill("/review-ui","UI 审查技能","请审查当前 UI 设计：",".agents/skills/ui/SKILL.md");
                Assert(work.CustomSkills.Count==1,"custom skill saved");
                work.ApplySkill(work.CustomSkills[0]);
                Assert(work.Draft.Text.Contains("请审查当前 UI 设计：")&&work.Draft.References.Any(r=>r.Path=="/work/subproject/app/.agents/skills/ui/SKILL.md"),"skill applied with reference");
            }
            using(var work=new Workspace(store,_=>new(Creds,fake))){
                Assert(work.Network.CustomUrl=="https://edge.1molchuan.top/linuxdo"&&work.Network.ProxyUrl=="http://127.0.0.1:7890","custom DoH URL and FlClash proxy persisted");
                work.SetNetwork(new(false,"Cloudflare",true,null,"direct"));
                Assert(work.Network.ProxyUrl=="direct","direct proxy override accepted");
                await work.ConnectAsync(Creds);
                Assert(work.Settings.Model=="gemini"&&work.Settings.Effort=="high"&&work.Settings.ApprovalMode=="turbo"&&work.CustomSkills.Count==1,"catalog model and skills remembered across restart");
            }
        });
        await Test("RFC 8484 wireformat DoH query and compressed response parsing work for standard browser DoH endpoints",async()=>{
            var query=DohResolver.BuildDnsWireQuery("agy.yectech.uk",1);
            Assert(query.Length>16&&query[2]==1&&query[5]==1,"valid RFC 8484 wire query packet");
            var responsePacket=new byte[]{
                0x00,0x00,0x81,0x80,0x00,0x01,0x00,0x02,0x00,0x00,0x00,0x00,
                0x03,(byte)'a',(byte)'g',(byte)'y',0x07,(byte)'y',(byte)'e',(byte)'c',(byte)'t',(byte)'e',(byte)'c',(byte)'h',0x02,(byte)'u',(byte)'k',0x00,
                0x00,0x01,0x00,0x01,
                0xC0,0x0C,0x00,0x01,0x00,0x01,0x00,0x00,0x00,0x48,0x00,0x04,162,159,150,47,
                0xC0,0x0C,0x00,0x01,0x00,0x01,0x00,0x00,0x00,0x3C,0x00,0x04,162,159,139,152
            };
            var parsed=DohResolver.ParseDnsWireResponse(responsePacket,1);
            Assert(parsed.Success&&parsed.Addresses.Length==2&&parsed.Addresses[0].ToString()=="162.159.150.47"&&parsed.Ttl==60,"parsed compressed wireformat A records");
            await Task.CompletedTask;
        });
        Test("Composer Enter and Ctrl+Enter shortcuts route send, newline, IME, queue and steer",()=>{
            Assert(ComposerShortcuts.ShouldSuppressEditorNewline("enter",false,false,false,false),"enter mode suppresses bare enter newline");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",false,false,false,false,false,false,true,true,false)==ComposerKeyAction.Send,"enter sends when idle");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",true,false,false,false,false,false,true,true,false)==ComposerKeyAction.Send,"ctrl+enter also sends in enter mode");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",false,false,false,false,false,true,false,true,true)==ComposerKeyAction.Enqueue,"enter enqueues while running");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",true,false,false,false,false,true,false,true,true)==ComposerKeyAction.Enqueue,"ctrl+enter enqueues while running");
            Assert(!ComposerShortcuts.ShouldSuppressEditorNewline("enter",false,true,false,false),"shift+enter allows newline");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",false,true,false,false,false,false,true,true,false)==ComposerKeyAction.None,"shift+enter does not send");
            Assert(!ComposerShortcuts.ShouldSuppressEditorNewline("enter",false,false,false,true),"IME composing bare enter commits composition");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",false,false,false,true,false,false,true,true,false)==ComposerKeyAction.None,"IME composing does not send");
            Assert(ComposerShortcuts.ShouldSuppressEditorNewline("enter",false,false,false,false),"repeat key suppresses newline");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",false,false,false,false,true,false,true,true,false)==ComposerKeyAction.None,"repeat key does not resend");
            Assert(ComposerShortcuts.ResolveEnterAction("enter",true,true,false,false,false,true,false,true,true)==ComposerKeyAction.Steer,"ctrl+shift+enter steers while running");

            Assert(!ComposerShortcuts.ShouldSuppressEditorNewline("ctrl-enter",false,false,false,false),"ctrl-enter mode allows bare enter newline");
            Assert(ComposerShortcuts.ResolveEnterAction("ctrl-enter",false,false,false,false,false,false,true,true,false)==ComposerKeyAction.None,"ctrl-enter mode bare enter does not send");
            Assert(ComposerShortcuts.ShouldSuppressEditorNewline("ctrl-enter",true,false,false,false),"ctrl-enter mode suppresses ctrl+enter newline");
            Assert(ComposerShortcuts.ResolveEnterAction("ctrl-enter",true,false,false,false,false,false,true,true,false)==ComposerKeyAction.Send,"ctrl-enter sends in ctrl-enter mode");
            Assert(ComposerShortcuts.ResolveEnterAction("ctrl-enter",true,false,false,false,false,true,false,true,true)==ComposerKeyAction.Enqueue,"ctrl-enter enqueues while running in ctrl-enter mode");
        });
        await Test("SendShortcut preference defaults to enter and persists across restarts",async()=>{
            var store=new MemoryStore();var fake=new Fake();
            using(var work=new Workspace(store,_=>new(Creds,fake))){
                await work.ConnectAsync(Creds);
                Assert(work.SendShortcut=="enter","defaults to enter");
                work.SetSendShortcut("ctrl-enter");
                Assert(work.SendShortcut=="ctrl-enter","updated to ctrl-enter");
            }
            using(var work=new Workspace(store,_=>new(Creds,fake))){
                await work.ConnectAsync(Creds);
                Assert(work.SendShortcut=="ctrl-enter","persisted across restart");
            }
        });
        await Test("Hook-based steering injects delivery=steer without stopping active turn when server advertises steering",async()=>{
            var store=new MemoryStore();var fake=new Fake{StartRunning=true,EnableSteering=true,RunOnSubmit=true};
            using var work=new Workspace(store,_=>new(Creds,fake));
            await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
            Assert(work.Selected!.Running,"running before hook steer");
            work.UpdateDraft("不停止工具，下一步按新要求调整");
            await work.SteerNowAsync();
            Assert(fake.Stops==0&&fake.Submissions==1&&fake.LastDelivery=="steer"&&work.Pending is null&&work.Draft.Text=="","lossless hook steer dispatched without stop");
        });
        await Test("Official auto mode is accepted when server advertises autoMode and guarded on older gateways",async()=>{
            var store=new MemoryStore();var legacyFake=new Fake{EnableAutoMode=false};
            using(var work=new Workspace(store,_=>new(Creds,legacyFake))){
                await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
                var rejected=false;
                try{await work.ConfigureAsync(new("gemini","low","review","auto","/work"));}
                catch(InvalidOperationException){rejected=true;}
                Assert(rejected&&work.Settings.Mode=="plan","legacy server guards auto mode without corrupting settings");
            }
            var newFake=new Fake{EnableAutoMode=true};
            using(var work=new Workspace(store,_=>new(Creds,newFake))){
                await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
                await work.ConfigureAsync(new("gemini","low","turbo","auto","/work"));
                Assert(work.Settings.Mode=="auto","1.6.0 gateway accepts and persists auto mode");
            }
        });
        Test("TimelinePresentation interleaves thinking and consecutive tool groups in chronological order",()=>{
            var msg=new ChatMessage(
                "m1",
                "assistant",
                "最终结论",
                null,
                [
                    new("1","read_file","DONE",JsonSerializer.SerializeToElement(new{Path="/work/scratch/output.txt",StartLine=58,EndLine=120}),"ok",false),
                    new("2","edit_file","DONE",JsonSerializer.SerializeToElement(new{Path="/work/scratch/generate_coord_svgs.py",Target="a = 1\nb = 2",Replacement="a = 1\nb = 20\nc = 30"}),"ok",false),
                    new("4","run_command","DONE",JsonSerializer.SerializeToElement(new{CommandLine="python3 validate.py"}),"ok",false),
                    new("5","read_file","ACTIVE",JsonSerializer.SerializeToElement(new{Path="/work/validation/svg_report.json",StartLine=1,EndLine=300}),"",false)
                ],
                [
                    new(0,"","First thinking block"),
                    new(3,"","Second thinking block"),
                    new(6,"最终结论",null)
                ],
                null,
                "最终结论");
            var turn=TimelinePresentation.Build(msg,isRunning:false);
            Assert(turn.FinalAnswer=="最终结论","final answer extracted");
            Assert(turn.Sections.Length==4,"interleaved 4 sections: thinking, tools, thinking, tools");
            Assert(turn.Sections[0].Kind==TimelineSectionKind.Thinking&&turn.Sections[0].Text=="First thinking block","section 0 thinking");
            Assert(turn.Sections[1].Kind==TimelineSectionKind.ToolGroup&&turn.Sections[1].Tools.Length==2,"section 1 tool group");
            Assert(turn.Sections[2].Kind==TimelineSectionKind.Thinking&&turn.Sections[2].Text=="Second thinking block","section 2 thinking");
            Assert(turn.Sections[3].Kind==TimelineSectionKind.ToolGroup&&turn.Sections[3].Tools.Length==2,"section 3 tool group");
            var brief=TimelinePresentation.DescribeTool(turn.Sections[1].Tools[0]);
            Assert(brief.Action=="读取"&&brief.Detail=="scratch/output.txt #L58-120"&&!brief.Active,"tool brief with line range");
            var activeBrief=TimelinePresentation.DescribeTool(turn.Sections[3].Tools[1]);
            Assert(activeBrief.Active&&activeBrief.Detail=="validation/svg_report.json #L1-300","active tool brief");
            var settled=TimelinePresentation.SummarizeSettled(turn.Sections);
            Assert(settled.Title.Contains("修改 1 个文件")&&settled.Title.Contains("读取 2 个文件")&&settled.Title.Contains("执行 1 条命令")&&settled.Title.Contains("2 段思考"),"settled summary counts edits/reads/commands/thinking");
            Assert(settled.Detail.Contains("scratch/generate_coord_svgs.py")&&settled.TotalAdded==2&&settled.TotalRemoved==1&&settled.FileChanges.Length==1,"settled summary computes exact +added/-removed diff counts");
        });
        await Test("BTW side-question sends lossless steer progress check without stopping active turn",async()=>{
            var store=new MemoryStore();var fake=new Fake{StartRunning=true,EnableSteering=true,RunOnSubmit=true};
            using var work=new Workspace(store,_=>new(Creds,fake));
            await work.ConnectAsync(Creds);await work.SelectAsync(Sid);
            await work.BtwAsync();
            Assert(fake.Stops==0&&fake.Submissions==1&&fake.LastDelivery=="steer","one-click BTW sends lossless steer without stopping");
            work.UpdateDraft("/btw 现在改了几个文件？");
            await work.BtwAsync();
            Assert(fake.Stops==0&&fake.Submissions==2&&fake.LastDelivery=="steer"&&work.Draft.Text=="","custom /btw clears draft and sends lossless steer");
        });
        await Test("WindowsSecurity, SCP settings, single-side deliverables and ExecutionEngine",async()=>{
            Assert(WindowsSecurity.ClassifyDangerousCommand("reg add HKLM\\Software\\Test /v A /d 1").Length>0,"registry write flagged as dangerous");
            Assert(WindowsSecurity.ClassifyDangerousCommand("Stop-Service Spooler").Length>0,"service stop flagged as dangerous");
            Assert(WindowsSecurity.ClassifyDangerousCommand("dotnet build -c Release").Length==0,"normal build command is safe");
            Assert(FileRules.MaxFile==2L*1024*1024*1024,"2 GiB max file limit lifted");
            Assert(FileRules.IsWindowsOnlyDeliverable("AGY-PC-Setup.exe")&&FileRules.IsWindowsOnlyDeliverable("AGY-PC-win-x64.zip"),"Windows deliverables stay on Windows");
            Assert(!FileRules.IsWindowsOnlyDeliverable("report.pdf")&&!FileRules.IsWindowsOnlyDeliverable("app.ipa"),"cross-platform files upload to server");
            var scp=new ScpSettings(true,"10.0.0.5",22,"ubuntu","",25);
            Assert(scp.IsConfigured&&scp.ThresholdBytes==25L*1024*1024,"SCP config threshold");
            var uac=new Approval(Guid.NewGuid().ToString(),Sid,"windows_uac_approval",JsonDocument.Parse("{}").RootElement,0,9999999999,"uac_question","Windows UAC","确认执行？","需要重启打印服务",["系统服务与驱动控制"],"windows","Stop-Service Spooler");
            Assert(uac.IsUacQuestion&&!uac.IsInteractiveQuestion,"UAC question detected");
            var q=new Approval(Guid.NewGuid().ToString(),Sid,"ask_question",JsonDocument.Parse("{}").RootElement,0,9999999999,"question","AGY 向你提问");
            Assert(q.IsInteractiveQuestion&&!q.IsUacQuestion,"interactive question detected");
            using var engine=new ExecutionEngine();
            int writes=0;
            engine.EnqueuePersistence(()=>Interlocked.Increment(ref writes));
            await engine.FlushPersistenceAsync(()=>Interlocked.Increment(ref writes),TimeSpan.FromSeconds(2));
            Assert(writes>=1,"background persistence lane executes off-UI");
        });
        Test("ToolExecutionAnalyzer formats commands, exit codes, reads, checklists and device builds intuitively",()=>{
            var chainedCmd=new ToolCall(
                "10","run_command","DONE",
                JsonSerializer.SerializeToElement(new{CommandLine="/home/ubuntu/.local/bin/gh pr list -R ddyec/stillward-ui-v2 --state open; git -C /home/ubuntu/test/stillward-ui-draft status -sb"}),
                "Command exited with code 0.",false);
            var m1=ToolExecutionAnalyzer.Analyze(chainedCmd);
            Assert(m1.Category==ToolCategory.Command&&m1.ExitCode==0&&m1.OutcomeTone==ToolOutcomeTone.Success,"exit 0 recognized");
            Assert(m1.CommandSegments.Length==2&&m1.Headline.StartsWith("gh pr list")&&m1.Headline.EndsWith("(+1)"),"chained command split and binary prefix cleaned");
            Assert(m1.OutputBody==""&&m1.OutcomeBadge=="退出码 0"&&m1.EmptyOutputHint.Contains("退出码 0"),"clean empty output hint");

            var failedCmd=new ToolCall(
                "11","run_command","DONE",
                JsonSerializer.SerializeToElement(new{CommandLine="cd /home/ubuntu/test/AGY-PC && dotnet build",toolSummary="编译客户端"}),
                "Command exited with code 1.\n\nCommand output:\nerror CS1002: ; expected\nBuild FAILED.",true);
            var m2=ToolExecutionAnalyzer.Analyze(failedCmd);
            Assert(m2.Headline=="编译客户端"&&m2.WorkingDirectory=="/home/ubuntu/test/AGY-PC"&&m2.ExitCode==1&&m2.OutcomeTone==ToolOutcomeTone.Error,"summary, cwd and failure exit parsed");
            Assert(m2.OutputLineCount==2&&m2.OutputBody.StartsWith("error CS1002"),"redundant Command output header stripped");

            var readTool=new ToolCall(
                "12","read_file","DONE",
                JsonSerializer.SerializeToElement(new{Path="/home/ubuntu/test/AGY-PC/AGENTS.md",StartLine=1,EndLine=64}),
                "Showing lines 1-64 of 64\n# AGY-PC\nline 2",false);
            var m3=ToolExecutionAnalyzer.Analyze(readTool);
            Assert(m3.Category==ToolCategory.Read&&m3.OutcomeBadge=="64 行"&&m3.LineRangeLabel=="全文共 64 行"&&m3.OutputBody.StartsWith("# AGY-PC"),"read_file strips Showing lines header");

            var stepsTool=new ToolCall(
                "13","update_steps","DONE",
                JsonSerializer.SerializeToElement(new{steps=new[]{new{title="调研结构",status="done"},new{title="美化执行卡片",status="in_progress"},new{title="实机编译",status="pending"}}}),
                "OK",false);
            var m4=ToolExecutionAnalyzer.Analyze(stepsTool);
            Assert(m4.Category==ToolCategory.Checklist&&m4.ChecklistSteps.Length==3&&m4.Headline=="美化执行卡片"&&m4.OutcomeBadge=="1/3 完成","checklist parsed into structured items");

            var buildTool=new ToolCall(
                "14","mcp_agy-connected-devices_connected_device_build","DONE",
                JsonSerializer.SerializeToElement(new{command="dotnet build",subdirectory="AGY-PC",platform="windows",toolSummary="Windows 编译"}),
                "{\"status\":\"succeeded\",\"result\":{\"exitCode\":0,\"durationMs\":4200,\"log\":\"Build succeeded.\\n0 Warning(s)\\n0 Error(s)\"}}",false);
            var m5=ToolExecutionAnalyzer.Analyze(buildTool);
            Assert(m5.Category==ToolCategory.DeviceBuild&&m5.ExitCode==0&&m5.OutcomeTone==ToolOutcomeTone.Success&&m5.OutputBody.Contains("Build succeeded."), "device build log extracted from JSON");
        });
        Console.WriteLine($"{passed} meaningful checks passed.");
    }
    sealed class DnsFake:HttpMessageHandler {
        public int Calls,Ttl=60;public bool FailV6,Loopback;public bool SafeRequests=true;public string? Body,LastQuery;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();Interlocked.Increment(ref Calls);LastQuery=request.RequestUri!.Query;
            SafeRequests &= request.Headers.Authorization is null && !request.Headers.Contains("Cookie") && request.Headers.Accept.ToString()=="application/dns-json";
            var type=request.RequestUri.Query.EndsWith("type=28")?28:1;
            if(FailV6&&type==28)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var ip=type==1?(Loopback?"127.0.0.1":"192.0.2.1"):"2001:db8::1";
            var body=Body??JsonSerializer.Serialize(new{Status=0,Answer=new[]{new{type,TTL=Ttl,data=ip}}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/dns-json")});
        }
    }
    sealed class MemoryStore:IStateStore {
        private byte[]? data;
        public bool Fail;
        public AppState Load()=>data is null?new():JsonSerializer.Deserialize<AppState>(data,Wire.Json)!;
        public void Save(AppState value){if(Fail)throw new IOException("disk full");data=JsonSerializer.SerializeToUtf8Bytes(value,Wire.Json);}
    }
    sealed class Fake:HttpMessageHandler {
        public static readonly byte[] Binary=[0,255,1,127,0];
        public int Error,Calls,Submissions,Stops;public string Profile="A";public bool LoseBeforeAdmission,LoseAfterAdmission,OldTurbo,StartRunning,RunOnSubmit,EnableSteering,EnableAutoMode;
        public byte[]? UploadBytes;public string? LastAuthorization,LastBody,LastRequestID,LastDelivery;public string[] LastReferences=[];
        private Session snapshot=new(Sid,"old history","/work","gemini-low","plan",0,false,"","",1,[],"gemini","low","review",[]);
        public void SetRunning(bool running)=>snapshot=snapshot with{Running=running,Revision=snapshot.Revision+1};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(StartRunning){StartRunning=false;snapshot=snapshot with{Running=true};}
            Calls++;LastAuthorization=request.Headers.Authorization?.ToString();var path=request.RequestUri!.AbsolutePath;
            if(Error!=0)return new((HttpStatusCode)Error){Content=new StringContent("failure")};
            object value;
            if(path.EndsWith("/status"))value=new GatewayStatus("AGY",1,["/work"],"gemini-low",Profile,new(true,true,true,true,true,false,false,EnableSteering,EnableSteering,EnableAutoMode));
            else if(path.EndsWith("/models"))value=new ModelReply([new("gemini-low","Gemini (Low)")],[new("gemini","Gemini",[new("gemini-low","low"),new("gemini-high","high")],["low","high"],"low")]);
            else if(path.EndsWith("/attachments")){
                UploadBytes=await request.Content!.ReadAsByteArrayAsync(ct);var name=Uri.UnescapeDataString(request.RequestUri.Query.Split("name=")[1]);value=new Attachment(Guid.NewGuid().ToString(),name,"image/png",UploadBytes.Length,"/work/.agy-uploads/"+Sid+"/file");
            }
            else if(path.Contains("/approvals/")){LastBody=await request.Content!.ReadAsStringAsync(ct);value=snapshot;}
            else if(path.EndsWith("/workspace"))value=new FileListing("/work/project","",[]);
            else if(path.EndsWith("/files"))return new(HttpStatusCode.OK){Content=new ByteArrayContent(Binary)};
            else if(path.EndsWith("/stop")){Stops++;snapshot=snapshot with{Running=false,Revision=snapshot.Revision+1};value=snapshot;}
            else if(path.EndsWith("/events")){var content=new StringContent("data: "+JsonSerializer.Serialize(snapshot,Wire.Json)+"\n\n",Encoding.UTF8,"text/event-stream");return new(HttpStatusCode.OK){Content=content};}
            else if(path.EndsWith("/messages")){
                LastBody=await request.Content!.ReadAsStringAsync(ct);using var doc=JsonDocument.Parse(LastBody);LastRequestID=doc.RootElement.GetProperty("requestID").GetString();LastReferences=doc.RootElement.TryGetProperty("references",out var refs)?refs.Deserialize<string[]>()!:[];LastDelivery=doc.RootElement.TryGetProperty("delivery",out var del)?del.GetString():null;
                if(LoseBeforeAdmission)throw new HttpRequestException("disconnected before admission");
                if(snapshot.Messages?.Any(m=>m.Id==LastRequestID)!=true){Submissions++;snapshot=snapshot with{Running=RunOnSubmit,Revision=snapshot.Revision+1,Messages=[new(LastRequestID!,"user",doc.RootElement.GetProperty("text").GetString()??"",[],[],[])]};}
                if(LoseAfterAdmission){LoseAfterAdmission=false;throw new HttpRequestException("lost response");}value=snapshot;
            }else if(path.EndsWith("/sessions")){value=request.Method==HttpMethod.Post?snapshot:new SessionsReply([snapshot]);}
            else if(request.Method==HttpMethod.Patch&&path.Contains("/sessions/")){
                LastBody=await request.Content!.ReadAsStringAsync(ct);using var doc=JsonDocument.Parse(LastBody);
                snapshot=snapshot with{
                    Mode=doc.RootElement.TryGetProperty("mode",out var m)&&m.GetString() is{Length:>0} ms?ms:snapshot.Mode,
                    ApprovalMode=doc.RootElement.TryGetProperty("approvalMode",out var a)&&a.GetString() is{Length:>0} ap?ap:snapshot.ApprovalMode,
                    Revision=snapshot.Revision+1
                };
                value=snapshot;
            }
            else value=OldTurbo?snapshot with{ApprovalMode="turbo",Mode="accept-edits"}:snapshot;
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value,Wire.Json),Encoding.UTF8,"application/json")};
        }
        protected override void Dispose(bool disposing){/* Fixtures can simulate the same server across client restarts. */}
    }
}
