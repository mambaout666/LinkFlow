"""Offline HTTP fixture; only synthetic bytes are used."""
import sys, time, hashlib, re, threading, subprocess, pathlib, socket
from http.server import ThreadingHTTPServer,BaseHTTPRequestHandler
block=bytes((i*31+77)%251 for i in range(1024*256))
data=block*41+b'linkflow_test'
sha=hashlib.sha256(data).hexdigest()
lock=threading.Lock()
sent=0
cut=False
class Handler(BaseHTTPRequestHandler):
    def log_message(self,*_):pass
    def do_GET(self):
        global sent,cut
        try:
            if self.path=='/redirect':
                self.send_response(302);self.send_header("Location","/file");self.end_headers();return
            html=self.path=='/html'
            out=(b'<html><a href="/redirect" download="x.zip">zip</a><a href="/x.zip">files</a><img src="/pic.png"/><a href="/x.zip">zip</a><a href="javascript:alert(1)" download>no</a></html>' if html else data)
            if self.path=='/zero':out=b''
            if self.path=='/total':out=str(sent).encode()
            m=re.fullmatch('bytes=([0-9]+)-([0-9]+)',self.headers.get('Range',''))
            ran=m and self.path not in ('/plain','/stream','/total','/zero')
            a,b=(int(m[1]),min(len(out),int(m[2])+1)) if ran else (0,len(out))
            self.send_response(206 if ran and self.path!='/range200' else 200)
            if ran:self.send_header('Content-Range',f'bytes {a+(1 if self.path=="/wrong" and b-a>1 else 0)}-{b-1}/{len(out)}')
            if self.path!='/stream':self.send_header('Content-Length',str(b-a))
            self.send_header('Content-Type','text/html' if html else 'application/octet-stream')
            self.send_header('ETag','"test-etag-02"')
            if not html:self.send_header('Content-Disposition',"attachment; filename*=UTF-8''%E4%B8%AD%E6%96%87%20test.bin")
            self.end_headers()
            with lock:
                if self.path=='/drop' and b-a>1 and not cut:
                    cut=True;b=a+48112
            for i in range(a,b,32768):
                chunk=out[i:min(b,i+32768)]
                self.wfile.write(chunk)
                if self.path=='/slow':
                    with lock: sent+=len(chunk)
                    time.sleep(.009)
        except (ConnectionError,socket.timeout):pass
if __name__=='__main__':
    root=pathlib.Path(__file__).resolve().parents[1]
    with ThreadingHTTPServer(('127.0.0.1',0),Handler) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        url=f'http://127.0.0.1:{server.server_port}'
        for t in sys.argv[1:] or ['EngineTests']:
            for case in (['pause','resume'] if t=='EngineTests' else ['smoke']):
                subprocess.run([str(root/'work'/(t+'.exe')),url,sha,case],cwd=root,check=True,timeout=75)
        server.shutdown()
