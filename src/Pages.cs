using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Web;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;
using System.Threading;

namespace LinkFlow {
    internal static class Pages {
        static object Api(string url,CancellationToken token) {
            using(var c=Connection.Open(url,-1,-1,null,token)) {
                if(WebFiles.Html(c.Response))throw new UserError("站点返回了网页，请确认该资源允许公开访问。");
                try{return new JavaScriptSerializer{MaxJsonLength=12*1024*1024}.DeserializeObject(c.ReadText(10*1024*1024));}
                catch(ArgumentException){throw new UserError("站点返回的文件列表过大或格式有变化，请打开具体文件的链接。");}
            }
        }
        static string Get(object x,string key){
            var d=x as IDictionary<string,object>;object val;
            return d!=null&&d.TryGetValue(key,out val)?Convert.ToString(val):"";
        }
        static long Num(object x,string key){long n;return long.TryParse(Get(x,key),out n)?n:-1;}
        static object Child(object x,string key){
            var d=x as IDictionary<string,object>;object value;
            return d!=null&&d.TryGetValue(key,out value)?value:null;
        }
        static IEnumerable<object> Items(object o){return o as object[]??new object[0];}
        static string EscapePath(string p){return string.Join("/",p.Split('/').Select(x=>Uri.EscapeDataString(x)));}
        static List<Source> Hub(Uri u,Match m,CancellationToken ct){
            var list=new List<Source>();
            string host=u.GetLeftPart(UriPartial.Authority);
            string kind=m.Groups[1].Value.TrimEnd('/');
            string repo=m.Groups[2].Value,revision=m.Groups[3].Success?m.Groups[3].Value:"main";
            string folder=Uri.UnescapeDataString(m.Groups[4].Value).Trim('/');
            string api=host+"/api/"+(kind==""?"models":kind)+"/"+repo+"/revision/"+revision+"?blobs=true";
            object data=Api(api,ct);
            foreach(var f in Items(Child(data,"siblings"))){
                string file=Get(f,"rfilename");if(file==""||file==".gitattributes"||(folder!=""&&!file.StartsWith(folder+"/",StringComparison.Ordinal)))continue;
                string link=host+"/"+m.Groups[1].Value+repo+"/resolve/"+revision+"/"+EscapePath(file);
                list.Add(new Source{Url=link,Name=Texts.SafeName(file),Size=Num(f,"size"),Hash=Texts.Sha(Get(Child(f,"lfs"),"sha256")),Description=file});
            }
            return list.OrderByDescending(v=>v.Size).ToList();
        }
        static List<Source> ModelScope(Uri u,Match m,CancellationToken ct){
            var list=new List<Source>();
            string host=u.GetLeftPart(UriPartial.Authority), repo=m.Groups[1].Value;
            string rev=m.Groups[2].Success?m.Groups[2].Value:"master";
            string folder=Uri.UnescapeDataString(m.Groups[3].Value).Trim('/');
            var q=HttpUtility.ParseQueryString(u.Query);
            if(q["Revision"]!=null)rev=Uri.EscapeDataString(q["Revision"]);
            object data=Api(host+"/api/v1/models/"+repo+"/repo/files?Revision="+rev+"&Recursive=true",ct);
            foreach(var f in Items(Child(Child(data,"Data"),"Files"))){
                string name=Get(f,"Path");
                if(Get(f,"Type")!="blob"||name==""||name==".gitattributes"||(folder!=""&&!name.StartsWith(folder+"/",StringComparison.Ordinal)))continue;
                string link=host+"/models/"+repo+"/resolve/"+rev+"/"+EscapePath(name);
                list.Add(new Source{Url=link,Name=Texts.SafeName(name),Size=Num(f,"Size"),Hash=Texts.Sha(Get(f,"Sha256")),Description=name});
            }
            return list.OrderByDescending(v=>v.Size).ToList();
        }
        static List<Source> Github(Match m,CancellationToken ct){
            string root="https://api.github.com/repos/"+m.Groups[1].Value+"/releases/";
            object obj;
            try {obj=Api(root+(m.Groups[2].Success?"tags/"+m.Groups[2].Value:"latest"),ct);}
            catch(HttpFailure f){
                if(f.Code!=403&&f.Code!=429)throw;
                string tag=m.Groups[2].Value;
                string repo="https://github.com/"+m.Groups[1].Value+"/releases/";
                if(tag.Length==0){
                    using(var c=Connection.Open(repo+"latest",-1,-1,null,ct)){
                        string path=c.Url.AbsolutePath;
                        int idx=path.IndexOf("/releases/tag/",StringComparison.Ordinal);
                        if(idx<0)throw new UserError("GitHub 接口已限流，暂未识别到最新版本。");
                        tag=path.Substring(idx+14);
                    }
                }
                using(var c=Connection.Open(repo+"expanded_assets/"+tag,-1,-1,null,ct)){
                    return Extract(c.Url,c.ReadText(3*1024*1024)).Where(s=>new Uri(s.Url).Host=="github.com"&&s.Url.Contains("/releases/download/")).ToList();
                }
            }
            var list=new List<Source>();
            foreach(var x in Items(Child(obj,"assets"))){
                string link=Get(x,"browser_download_url");if(link=="")continue;
                list.Add(new Source{Url=WebFiles.Address(link).AbsoluteUri,Name=Texts.SafeName(Get(x,"name")),Size=Num(x,"size"),Hash=Texts.Sha(Get(x,"digest").Replace("sha256:","")),Description=Get(obj,"tag_name")});
            }
            return list;
        }
        static long CivitSize(object x){object size=Child(x,"sizeKB");return size==null?-1:(long)Math.Round(Convert.ToDouble(size)*1024);}
        static List<Source> Civit(Uri u, Match m, CancellationToken ct) {
            var ver=HttpUtility.ParseQueryString(u.Query)["modelVersionId"];
            var list=new List<Source>();object version;
            if(ver!=null&&Regex.IsMatch(ver,@"^\d+$")) version=Api("https://civitai.com/api/v1/model-versions/"+ver,ct);
            else {
                object obj=Api("https://civitai.com/api/v1/models/"+m.Groups[1].Value,ct);
                version=Items(Child(obj,"modelVersions")).FirstOrDefault();
            }
            foreach(var x in Items(Child(version,"files"))){
                string link=Get(x,"downloadUrl");if(link=="")continue;
                list.Add(new Source{Url=WebFiles.Address(link).AbsoluteUri,Name=Texts.SafeName(Get(x,"name")),Size=CivitSize(x),Hash=Texts.Sha(Get(Child(x,"hashes"),"SHA256")),Description=Get(version,"name")});
            }
            return list;
        }
        static readonly Regex Tag=new Regex(@"<(?<tag>a|audio|video|source|img|meta|link)\b(?<data>[^<>]{1,16000})>",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
        static readonly Regex Attr=new Regex(@"(?<key>[\w:-]+)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s""'<>]+))",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(300));
        static readonly Regex Resource=new Regex(@"\.(zip|rar|7z|tar|tgz|gz|bz2|xz|zst|iso|img|dmg|apk|exe|msi|deb|rpm|dmg|safetensors|bin|ckpt|onnx|gguf|pt|pth|sft|pkl|tflite|torrent|epub|pdf|docx?|xlsx?|pptx?|txt|csv|json|yaml|xml|md|log|psd|ai|otf|ttf|woff2?|mov|mp[34]|webm|mkv|avi|m4[av]|flac|wav|ogg|aac|jpe?g|webp|gif|svg|png|avif|heic|bmp|fbx|stl|obj|glb|blend|srt|ass|vtt)$",RegexOptions.IgnoreCase);
        internal static List<Source> Extract(Uri url,string doc){
            var list=new List<Source>();var seen=new HashSet<string>(StringComparer.Ordinal);
            doc=Regex.Replace(doc,@"<!--[\s\S]*?-->|<(script|style)\b[^>]*>[\s\S]*?</\1\s*>","",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
            foreach(Match tag in Tag.Matches(doc)){
                var attrs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                string data=tag.Groups["data"].Value;
                foreach(Match m in Attr.Matches(data))attrs[m.Groups["key"].Value]=WebUtility.HtmlDecode(m.Groups["v"].Value);
                string type=tag.Groups["tag"].Value.ToLowerInvariant();
                bool dl=Regex.IsMatch(data,@"\sdownload(?:[\s=]|$)",RegexOptions.IgnoreCase);
                string href;
                if(type=="meta"&&!Regex.IsMatch(data,"og:(image|audio|video)",RegexOptions.IgnoreCase))continue;
                if(type=="link"&&(!attrs.ContainsKey("rel")||attrs["rel"]!="enclosure"))continue;
                if(!attrs.TryGetValue(type=="meta"?"content":(type=="a"||type=="link"?"href":"src"),out href))continue;
                if(href==""||href.StartsWith("#"))continue;
                Uri target;if(!Uri.TryCreate(url,href,out target)||!(target.Scheme=="https"||target.Scheme=="http")||target.UserInfo.Length>0)continue;
                if(type=="a"&&!dl&&!Resource.IsMatch(target.AbsolutePath)&&!Regex.IsMatch(target.PathAndQuery,@"(/download(s)?(/|\?|$)|[?&](file|download)=|/resolve/)",RegexOptions.IgnoreCase))continue;
                string direct=WebFiles.Direct(target.AbsoluteUri);if(!seen.Add(direct))continue;
                string name=attrs.ContainsKey("download")&&attrs["download"]!=""?Texts.SafeName(attrs["download"]):WebFiles.FileName("",target);
                list.Add(new Source{Url=direct,Name=name,Description=target.Host+Uri.UnescapeDataString(target.AbsolutePath)});
                if(list.Count>=500)break;
            }
            return list;
        }
        public static List<Source> Parse(string input,CancellationToken ct){
            Uri u=WebFiles.Address(input);string path=u.AbsolutePath.TrimEnd('/');
            Match m;List<Source> files;
            if(WebFiles.IsHub(u.Host)&&(m=Regex.Match(path,@"^/(datasets/|spaces/)?([^/]+/[^/]+)(?:/tree/([^/]+)(/.*)?)?$")).Success)files=Hub(u,m,ct);
            else if((u.Host=="modelscope.cn"||u.Host=="www.modelscope.cn"||u.Host=="www.modelscope.ai"||u.Host=="modelscope.ai")&&(m=Regex.Match(path,@"^/models/([^/]+/[^/]+)(?:/(?:files|summary|tree/([^/]+)(/.*)?))?$")).Success)files=ModelScope(u,m,ct);
            else if((u.Host=="github.com"||u.Host=="www.github.com")&&(m=Regex.Match(path,@"^/([^/]+/[^/]+)/releases(?:/latest|/tag/(.+))?$")).Success)files=Github(m,ct);
            else if((u.Host=="civitai.com"||u.Host=="www.civitai.com")&&(m=Regex.Match(path,@"^/models/(\d+)(?:/.*)?$")).Success)files=Civit(u,m,ct);
            else{
                var file=WebFiles.Probe(input,ct);
                if(file!=null){
                    Match ms;
                    if((u.Host=="modelscope.cn"||u.Host=="www.modelscope.cn"||u.Host=="www.modelscope.ai"||u.Host=="modelscope.ai")&&
                       (ms=Regex.Match(path,@"^/models/([^/]+/[^/]+)/(?:blob|resolve)/([^/]+)/(.+)$")).Success&&file.Hash==""){
                        string name=Uri.UnescapeDataString(ms.Groups[3].Value);
                        try{
                            object obj=Api(u.GetLeftPart(UriPartial.Authority)+"/api/v1/models/"+ms.Groups[1].Value+"/repo/files?Revision="+ms.Groups[2].Value+"&Recursive=true",ct);
                            var entry=Items(Child(Child(obj,"Data"),"Files")).FirstOrDefault(x=>Get(x,"Path")==name&&Num(x,"Size")==file.Size);
                            file.Hash=Texts.Sha(Get(entry,"Sha256"));
                        }catch(Exception){ct.ThrowIfCancellationRequested();}
                    }
                    return new List<Source>{file};
                }
                using(var c=Connection.Open(WebFiles.Direct(input),-1,-1,null,ct)){
                    if(!WebFiles.Html(c.Response))throw new UserError("这个地址暂时未能识别，请换用文件直链。");
                    var doc=c.ReadText(3*1024*1024);
                    if(Regex.IsMatch(c.Url.AbsolutePath,@"(?:^|/)(login|signin|sign-in)(?:/|$)",RegexOptions.IgnoreCase)||Regex.IsMatch(doc,@"<input\b[^>]{0,500}\btype\s*=\s*['""]?password",RegexOptions.IgnoreCase))
                        throw new UserError("这是登录页面。请在浏览器完成授权，再粘贴有权限的文件直链。");
                    files=Extract(c.Url,doc);
                }
            }
            if(files.Count==0)throw new UserError("没有找到可下载的公开文件。动态页面、网盘分享或需要登录的页面，请提供文件直链。");
            return files;
        }
    }
}
