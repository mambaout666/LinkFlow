using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web;
using System.Globalization;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Linq;

namespace LinkFlow {
    internal sealed class UserError:Exception { internal UserError(string message):base(message){} }
    internal class HttpFailure:IOException {
        public int Code; public int RetryDelay;
        internal HttpFailure(int code, int delay):base(MessageFor(code)){Code=code;RetryDelay=delay;}
        static string MessageFor(int code) {
            switch(code) {
                case 401: case 403: return "网站要求授权或链接已过期。请使用有访问权限的有效直链（HTTP "+code+"）。";
                case 404: return "链接指向的文件不存在（404）。请检查地址或版本。";
                case 429: return "网站限制了请求频率（429）。请稍后重试，或减少连接数。";
                case 416: return "服务端无法提供这个文件区间（416）。";
                default: return "服务器返回 HTTP "+code+"。";
            }
        }
        public bool Transient {get{return Code==408||Code==425||Code==429||Code>=500;}}
    }
    internal static class Texts {
        public static string Size(long b) {
            if(b<0)return "大小未知";
            double n=b;int i=0;
            while(n>=1024 && i<5){n/=1024;i++;}
            return n.ToString(i==0?"0":(n>=100?"0.#":"0.##"),CultureInfo.InvariantCulture)+" "+new[]{"B","KiB","MiB","GiB","TiB","PiB"}[i];
        }
        public static string Error(Exception e) {
            if(e is AggregateException)e=((AggregateException)e).Flatten().InnerExceptions[0];
            if(e is UserError || e is HttpFailure)return e.Message;
            if(e is WebException) {
                WebExceptionStatus w=((WebException)e).Status;
                if(w==WebExceptionStatus.Timeout)return "连接超时，请检查网络后重试。";
                if(w==WebExceptionStatus.TrustFailure || w==WebExceptionStatus.SecureChannelFailure)return "服务器证书或安全连接异常。";
                return "未能连接服务器，请检查网址、网络或系统代理（"+w+"）。";
            }
            if(e is UnauthorizedAccessException)return "保存位置不可写，请选择其他文件夹。";
            if(e is PathTooLongException)return "路径过长，请选择更短的文件名或文件夹。";
            if(e is IOException)return "读写中断或磁盘空间不足。请检查网络和保存目录。";
            if(e is OperationCanceledException)return "已停止";
            return "无法处理此链接或文件，请检查地址和目录（"+e.GetType().Name+"）。";
        }
        public static string SafeName(string value) {
            string name=(value??"").Trim().Replace('\\','/');
            name=name.Substring(name.LastIndexOf('/')+1);
            name=Regex.Replace(name,@"[\x00-\x1f<>:""/\\|?*\u202A-\u202E\u2066-\u2069]","_").Trim(' ','.');
            if(name.Length==0)name="download";
            if(Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase))name="_"+name;
            if(name.Length>175) {
                string ext=Path.GetExtension(name);
                name=name.Substring(0,145)+(ext.Length<28?ext:"");
            }
            return name;
        }
        public static string Sha(string v) {return Regex.IsMatch(v??"","^[0-9a-fA-F]{64}$") ? v.ToLowerInvariant() : "";}
    }
    internal sealed class Source {
        public string Url,Name,Hash="",Description="",ETag="",Modified="";
        public long Size=-1;
        public bool Range;
        public string Host {get {return new Uri(Url).Host;}}
        public string Validator {get{return !String.IsNullOrEmpty(ETag)&&!ETag.StartsWith("W/")?ETag:Modified;}}
    }
    internal sealed class Connection:IDisposable {
        public HttpWebResponse Response; public Uri Url; public string Hash="";
        private CancellationTokenRegistration registration;
        public void Dispose(){if(Response!=null)Response.Dispose();registration.Dispose();}
        public static Connection Open(string url,long from,long to,string validator,CancellationToken ct) {
            Connection c=new Connection(); Uri u=WebFiles.Address(url);
            for(int hop=0;hop<=10;hop++){
                ct.ThrowIfCancellationRequested();
                var req=(HttpWebRequest)WebRequest.Create(u);
                req.UserAgent="LinkFlow/1.0 (Windows; Win64; x64)";
                req.Method="GET";req.KeepAlive=true;req.AllowAutoRedirect=false;
                req.Timeout=20000;req.ReadWriteTimeout=26000;
                req.ServicePoint.Expect100Continue=false;
                req.Headers["Accept-Encoding"]="identity";
                if(from>=0){
                    if(to<0)req.AddRange(from);else req.AddRange(from,to);
                    if(!String.IsNullOrEmpty(validator))req.Headers["If-Range"]=validator;
                }
                c.registration=ct.Register(()=>req.Abort());
                try {
                    c.Response=(HttpWebResponse)req.GetResponse(); c.Url=u;
                    var resp=c.Response;int status=(int)resp.StatusCode;
                    string oid=Texts.Sha((resp.Headers["X-Linked-Etag"]??"").Trim('"'));
                    if(oid.Length>0)c.Hash=oid;
                    if(status==301||status==302||status==303||status==307||status==308){
                        Uri next;
                        if(!Uri.TryCreate(u,resp.Headers["Location"],out next))throw new UserError("服务器返回了无效的跳转地址。");
                        if(u.Scheme=="https"&&next.Scheme=="http")throw new UserError("已拦截从 HTTPS 降级到 HTTP 的重定向。");
                        u=WebFiles.Address(next.AbsoluteUri);
                        c.Dispose();c.Response=null;continue;
                    }
                    if(status!=200&&status!=206)throw new HttpFailure(status,0);
                    var enc=(resp.ContentEncoding??"").ToLowerInvariant();
                    if(enc!=""&&enc!="identity"&&enc!="gzip"&&enc!="deflate")throw new UserError("服务器使用了不支持的内容编码。");
                    return c;
                }catch(WebException ex){
                    var err=ex.Response as HttpWebResponse;
                    c.Dispose();
                    if(err!=null){
                        int n;int.TryParse(err.Headers["Retry-After"],out n);
                        int code=(int)err.StatusCode;err.Dispose();
                        throw new HttpFailure(code,Math.Min(180,Math.Max(0,n)));
                    }
                    ct.ThrowIfCancellationRequested();throw;
                }catch{c.Dispose();throw;}
            }
            throw new UserError("重定向次数过多，请换用最终链接。");
        }
        public bool Ranged {get{return Response.StatusCode==HttpStatusCode.PartialContent||!String.IsNullOrWhiteSpace(Response.Headers["Content-Range"]);}}
        public bool Compressed {get{return !String.IsNullOrEmpty(Response.ContentEncoding)&&Response.ContentEncoding!="identity";}}
        public Stream Body(){
            Stream s=Response.GetResponseStream();
            if(Response.ContentEncoding=="gzip")return new System.IO.Compression.GZipStream(s,System.IO.Compression.CompressionMode.Decompress);
            if(Response.ContentEncoding=="deflate")return new System.IO.Compression.DeflateStream(s,System.IO.Compression.CompressionMode.Decompress);
            return s;
        }
        public string ReadText(int max) {
            using(var input=Body())using(var buf=new MemoryStream()){
                byte[] data=new byte[16384];int n;
                while(buf.Length<max && (n=input.Read(data,0,(int)Math.Min(max-buf.Length,data.Length)))>0)buf.Write(data,0,n);
                Encoding enc=Encoding.UTF8;
                var cs=Regex.Match(Response.ContentType??"", @"charset\s*=\s*[""']?([\w\-]+)",RegexOptions.IgnoreCase);
                if(cs.Success)try{enc=Encoding.GetEncoding(cs.Groups[1].Value);}catch{}
                return enc.GetString(buf.ToArray()).TrimStart('\ufeff');
            }
        }
    }
    internal static class WebFiles {
        public static void Init(){
            ServicePointManager.DefaultConnectionLimit=64;
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue=false;
            ServicePointManager.UseNagleAlgorithm=false;
            int cpu,io;ThreadPool.GetMinThreads(out cpu,out io);ThreadPool.SetMinThreads(Math.Max(48,cpu),io);
        }
        public static Uri Address(string input) {
            string s=(input??"").Trim().Trim('<','>','"');
            if(s.StartsWith("www.",StringComparison.OrdinalIgnoreCase))s="https://"+s;
            if(s.Length>16384)throw new UserError("链接过长，请换用原始下载页。");
            Uri u;
            if(!Uri.TryCreate(s,UriKind.Absolute,out u)||(u.Scheme!="http"&&u.Scheme!="https")||String.IsNullOrEmpty(u.Host)||u.UserInfo.Length!=0)
                throw new UserError("请输入 HTTP 或 HTTPS 链接。暂不支持磁力、网盘专用协议或带账号密码的网址。");
            return u;
        }
        public static bool IsHub(string host){return host=="huggingface.co"||host=="hf.co"||host=="hf-mirror.com";}
        public static string Direct(string input){
            Uri u=Address(input);string host=u.Host;
            string s=u.GetLeftPart(UriPartial.Query);
            if(IsHub(host)||host=="modelscope.cn"||host=="www.modelscope.cn"||host=="modelscope.ai"||host=="www.modelscope.ai"){
                if(u.AbsolutePath.Contains("/blob/"))s=Regex.Replace(s,@"^([^?]+?)/blob/","$1/resolve/");
            }else if(host=="github.com"||host=="www.github.com"){
                var m=Regex.Match(u.AbsolutePath,@"^/([^/]+/[^/]+)/blob/(.+)$");
                if(m.Success)s="https://raw.githubusercontent.com/"+m.Groups[1].Value+"/"+m.Groups[2].Value+u.Query;
            }else if(host=="www.dropbox.com"||host=="dropbox.com"){
                var q=HttpUtility.ParseQueryString(u.Query);q["dl"]="1";s=u.GetLeftPart(UriPartial.Path)+"?"+q;
            }
            return s;
        }
        public static string FileName(string val,Uri uri) {
            var r=Regex.Match(val??"", @"(?:^|;)\s*filename\*\s*=\s*(?:[^']*'[^']*')?([^;]+)",RegexOptions.IgnoreCase);
            if(r.Success)return Texts.SafeName(Uri.UnescapeDataString(r.Groups[1].Value.Trim().Trim('"')));
            r=Regex.Match(val??"", @"(?:^|;)\s*filename\s*=\s*(?:""([^""]*)""|([^;]+))",RegexOptions.IgnoreCase);
            if(r.Success)return Texts.SafeName((r.Groups[1].Success?r.Groups[1]:r.Groups[2]).Value);
            return Texts.SafeName(Uri.UnescapeDataString(uri.Segments.LastOrDefault()??"download"));
        }
        public static bool Html(HttpWebResponse r){
            string ct=(r.ContentType??"").ToLowerInvariant();
            return (ct.Contains("text/html")||ct.Contains("application/xhtml+xml")) && !(r.Headers["Content-Disposition"]??"").TrimStart().StartsWith("attachment",StringComparison.OrdinalIgnoreCase);
        }
        public static long CheckRange(HttpWebResponse resp,long start,long end,long total){
            var m=Regex.Match(resp.Headers["Content-Range"]??"", @"^bytes\s+(\d+)-(\d+)/(\d+)$",RegexOptions.IgnoreCase);
            if(!m.Success)throw new UserError("服务器未按规范返回分段信息。");
            long a=long.Parse(m.Groups[1].Value),b=long.Parse(m.Groups[2].Value),n=long.Parse(m.Groups[3].Value);
            if(a!=start||b!=Math.Min(n-1,end)||b<a||n<=b||(total>=0&&n!=total)||(resp.ContentLength>=0&&resp.ContentLength!=b-a+1))
                throw new UserError("服务器返回的文件分段与请求不一致，已停止以避免损坏。");
            return n;
        }
        public static Source Probe(string link,CancellationToken ct) {
            string url=Direct(link);
            Connection c=null;
            try{
                try{c=Connection.Open(url,0,0,null,ct);}
                catch(HttpFailure e){if(e.Code!=416&&e.Code!=400&&e.Code!=403)throw;c=Connection.Open(url,-1,-1,null,ct);}
                var resp=c.Response;
                if(Html(resp))return null;
                var meta=new Source{Url=url,Name=FileName(resp.Headers["Content-Disposition"],c.Url),ETag=resp.Headers["ETag"]??"",Modified=resp.Headers["Last-Modified"]??"",Hash=c.Hash};
                if(meta.Hash=="" && !c.Compressed) {
                    var h=Regex.Match(resp.Headers["Digest"]??resp.Headers["Content-Digest"]??"","sha-256=[:]?([a-zA-Z0-9+/]{43}=)",RegexOptions.IgnoreCase);
                    if(h.Success && resp.StatusCode==HttpStatusCode.OK)meta.Hash=BitConverter.ToString(Convert.FromBase64String(h.Groups[1].Value)).Replace("-","").ToLowerInvariant();
                }
                if(c.Ranged&&!c.Compressed){
                    meta.Size=CheckRange(resp,0,0,-1);meta.Range=true;
                    if(resp.GetResponseStream().ReadByte()<0)throw new IOException();
                }else meta.Size=c.Compressed?-1:resp.ContentLength;
                if(IsHub(new Uri(url).Host)&&meta.Hash.Length>0)meta.ETag="";
                return meta;
            }finally{if(c!=null)c.Dispose();}
        }
    }
}
