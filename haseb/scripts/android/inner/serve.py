#!/usr/bin/env python3
"""سرور وب کوچک حاسب برای اندروید (فقط کتابخانه استاندارد پایتون).

دلیل وجود: API حاسب فایل ایستا سرو نمی‌کند و در استقرار عادی nginx این کار
را می‌کند؛ روی گوشی nginx نداریم. این اسکریپت:
  - فایل‌های ساخته‌شده فرانت (dist) را سرو می‌کند و برای مسیرهای SPA
    به index.html برمی‌گردد؛
  - درخواست‌های /api/ و /health را به API روی 127.0.0.1 پروکسی می‌کند
    (هم‌مبدأ، مثل nginx تولیدی؛ پس CORS لازم نیست و کوکی نشست کار می‌کند).
فقط همین پورت روی شبکه محلی باز است؛ API و دیتابیس از بیرون گوشی دیده
نمی‌شوند. برای آزمایش با داده نمونه است، نه داده واقعی شرکت.
"""

import http.client
import mimetypes
import os
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote, urlparse

WEB_ROOT = os.environ.get("HASEB_WEB_ROOT", "/opt/haseb-android/web")
WEB_PORT = int(os.environ.get("HASEB_WEB_PORT", "8080"))
API_PORT = int(os.environ.get("HASEB_API_PORT", "18080"))
MAX_BODY = 12 * 1024 * 1024  # کمی بالاتر از سقف 10MB آپلود در nginx تولیدی
HOP_BY_HOP = {
    "connection", "keep-alive", "proxy-authenticate", "proxy-authorization",
    "te", "trailer", "transfer-encoding", "upgrade", "host", "content-length",
}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "HasebAndroid/1.0"

    def log_message(self, fmt, *args):  # لاگ کوتاه، بدون هدر و بدنه
        sys.stderr.write("%s %s\n" % (self.address_string(), fmt % args))

    def do_GET(self):
        self._handle()

    def do_POST(self):
        self._handle()

    def do_PUT(self):
        self._handle()

    def do_PATCH(self):
        self._handle()

    def do_DELETE(self):
        self._handle()

    def _handle(self):
        path = urlparse(self.path).path
        if path.startswith("/api/") or path == "/health" or path.startswith("/health/"):
            self._proxy()
        elif self.command in ("GET", "HEAD"):
            self._static(path)
        else:
            self.send_error(405)

    def do_HEAD(self):
        self._handle()

    def _proxy(self):
        length = int(self.headers.get("Content-Length") or 0)
        if length > MAX_BODY:
            self.send_error(413, "حجم درخواست بیش از حد مجاز است")
            return
        body = self.rfile.read(length) if length else None
        headers = {
            k: v for k, v in self.headers.items() if k.lower() not in HOP_BY_HOP
        }
        headers["X-Forwarded-For"] = self.client_address[0]
        headers["X-Forwarded-Proto"] = "http"
        conn = http.client.HTTPConnection("127.0.0.1", API_PORT, timeout=60)
        try:
            conn.request(self.command, self.path, body=body, headers=headers)
            resp = conn.getresponse()
            data = resp.read()
        except OSError:
            self.send_error(502, "API حاسب پاسخ نمی‌دهد؛ status.sh را بررسی کنید")
            return
        finally:
            conn.close()
        self.send_response(resp.status, resp.reason)
        for key, value in resp.getheaders():
            if key.lower() not in HOP_BY_HOP:
                self.send_header(key, value)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(data)

    def _static(self, path):
        rel = unquote(path).lstrip("/")
        full = os.path.normpath(os.path.join(WEB_ROOT, rel))
        if not full.startswith(os.path.normpath(WEB_ROOT)):
            self.send_error(403)
            return
        if not os.path.isfile(full):
            # مسیر SPA یا فایل ناموجود: index.html (خود برنامه 404 را نشان می‌دهد)
            full = os.path.join(WEB_ROOT, "index.html")
            if not os.path.isfile(full):
                self.send_error(503, "فرانت ساخته نشده است؛ install.sh را اجرا کنید")
                return
        ctype = mimetypes.guess_type(full)[0] or "application/octet-stream"
        with open(full, "rb") as fh:
            data = fh.read()
        self.send_response(200)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        if "/assets/" in path:
            self.send_header("Cache-Control", "public, immutable, max-age=31536000")
        else:
            self.send_header("Cache-Control", "no-cache")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "same-origin")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(data)


if __name__ == "__main__":
    server = ThreadingHTTPServer(("0.0.0.0", WEB_PORT), Handler)
    sys.stderr.write(
        "haseb-web روی پورت %d (فقط شبکه محلی)؛ API داخلی روی %d\n"
        % (WEB_PORT, API_PORT)
    )
    server.serve_forever()
