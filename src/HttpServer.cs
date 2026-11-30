using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RouteSplit.V4
{
    public sealed class HttpRequest
    {
        public string Method = "GET";
        public string RawPath = "/";
        public string Path = "/";
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = "";
        public string RemoteAddress = "";

        public string Header(string name)
        {
            string v;
            return Headers.TryGetValue(name, out v) ? v : null;
        }

        public string QueryValue(string name)
        {
            string v;
            return Query.TryGetValue(name, out v) ? v : null;
        }
    }

    public sealed class HttpResponse
    {
        public int Status = 200;
        public string ContentType = "application/json; charset=utf-8";
        public byte[] Body = new byte[0];
        public string DownloadName;
        public bool NoCache = true;

        public static HttpResponse Json(object value)
        {
            HttpResponse r = new HttpResponse();
            r.ContentType = "application/json; charset=utf-8";
            r.Body = Encoding.UTF8.GetBytes(RouteSplit.V4.Json.Serialize(value));
            return r;
        }

        public static HttpResponse Text(string text, string contentType)
        {
            HttpResponse r = new HttpResponse();
            r.ContentType = contentType ?? "text/plain; charset=utf-8";
            r.Body = Encoding.UTF8.GetBytes(text ?? "");
            return r;
        }

        public static HttpResponse Bytes(byte[] data, string contentType)
        {
            HttpResponse r = new HttpResponse();
            r.ContentType = contentType ?? "application/octet-stream";
            r.Body = data ?? new byte[0];
            return r;
        }

        public static HttpResponse Error(int status, string code, string message)
        {
            HttpResponse r = Json(J.Obj("ok", false, "error", code, "message", message));
            r.Status = status;
            return r;
        }
    }

    /// <summary>
    /// Tiny HTTP/1.1 server on 127.0.0.1. Deliberately avoids HttpListener (which
    /// needs an admin URL ACL) and any file-system serving.
    /// </summary>
    public sealed class HttpServer
    {
        private readonly Func<HttpRequest, HttpResponse> _handler;
        private readonly string _token;
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private int _port;

        public HttpServer(Func<HttpRequest, HttpResponse> handler, string token)
        {
            _handler = handler;
            _token = token;
        }

        public int Port { get { return _port; } }
        public bool Running { get { return _running; } }
        public string Token { get { return _token; } }

        public bool Start(int preferredPort)
        {
            for (int i = 0; i < 30; i++)
            {
                int port = preferredPort + i;
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, port);
                    l.Server.NoDelay = true;
                    l.Start();
                    _listener = l;
                    _port = port;
                    _running = true;
                    _acceptThread = new Thread(AcceptLoop);
                    _acceptThread.IsBackground = true;
                    _acceptThread.Name = "RouteSplit.Http";
                    _acceptThread.Start();
                    Log.Info("Http", "本地界面服务已启动: http://127.0.0.1:" + port + "/");
                    return true;
                }
                catch (SocketException) { }
            }
            Log.Error("Http", "无法绑定本地端口 " + preferredPort + "-" + (preferredPort + 29));
            return false;
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
            try { if (_acceptThread != null) _acceptThread.Join(2000); } catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (SocketException) { continue; }
                catch (ObjectDisposedException) { break; }
                catch (Exception) { continue; }
                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(delegate(object state) { HandleClient(captured); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using (NetworkStream stream = client.GetStream())
                {
                    HttpRequest req = ReadRequest(stream, client);
                    if (req == null) return;
                    HttpResponse resp;
                    try
                    {
                        resp = _handler(req);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Http", "处理 " + req.Path + " 失败: " + ex.Message);
                        resp = HttpResponse.Error(500, "internal", ex.Message);
                    }
                    WriteResponse(stream, req, resp);
                }
            }
            catch (Exception) { }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private HttpRequest ReadRequest(NetworkStream stream, TcpClient client)
        {
            byte[] buffer = new byte[16384];
            MemoryStream ms = new MemoryStream();
            int headerEnd = -1;
            while (ms.Length < 16384)
            {
                int n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) return null;
                ms.Write(buffer, 0, n);
                byte[] data = ms.ToArray();
                headerEnd = IndexOfCrlfCrlf(data);
                if (headerEnd >= 0) break;
            }
            if (headerEnd < 0) return null;
            byte[] all = ms.ToArray();
            string headerText = Encoding.UTF8.GetString(all, 0, headerEnd);
            string[] lines = headerText.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0) return null;
            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 3) return null;

            HttpRequest req = new HttpRequest();
            req.Method = requestLine[0].ToUpperInvariant();
            req.RawPath = requestLine[1];
            req.RemoteAddress = client.Client.RemoteEndPoint == null ? "" : client.Client.RemoteEndPoint.ToString();
            int q = req.RawPath.IndexOf('?');
            string path = q >= 0 ? req.RawPath.Substring(0, q) : req.RawPath;
            string query = q >= 0 ? req.RawPath.Substring(q + 1) : "";
            req.Path = Uri.UnescapeDataString(path);
            if (query.Length > 0)
            {
                string[] parts = query.Split('&');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].Length == 0) continue;
                    int eq = parts[i].IndexOf('=');
                    string k = eq >= 0 ? parts[i].Substring(0, eq) : parts[i];
                    string v = eq >= 0 ? parts[i].Substring(eq + 1) : "";
                    try
                    {
                        req.Query[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v.Replace("+", " "));
                    }
                    catch { }
                }
            }
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string name = lines[i].Substring(0, colon).Trim();
                string value = lines[i].Substring(colon + 1).Trim();
                req.Headers[name] = value;
            }

            int contentLength = 0;
            string cl = req.Header("Content-Length");
            if (!string.IsNullOrEmpty(cl)) int.TryParse(cl, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
            if (contentLength < 0 || contentLength > 4 * 1024 * 1024) return null;

            // .NET's HttpWebRequest (PowerShell) sends Expect: 100-continue and waits
            // for the interim response before transmitting the body.
            string expect = req.Header("Expect");
            if (!string.IsNullOrEmpty(expect) && expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(cont, 0, cont.Length);
                stream.Flush();
            }

            int already = all.Length - (headerEnd + 4);
            byte[] body = new byte[contentLength];
            int copied = 0;
            if (already > 0)
            {
                copied = Math.Min(already, contentLength);
                Array.Copy(all, headerEnd + 4, body, 0, copied);
            }
            while (copied < contentLength)
            {
                int n = stream.Read(body, copied, contentLength - copied);
                if (n <= 0) break;
                copied += n;
            }
            req.Body = Encoding.UTF8.GetString(body, 0, copied);
            return req;
        }

        private static int IndexOfCrlfCrlf(byte[] data)
        {
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            }
            return -1;
        }

        private void WriteResponse(NetworkStream stream, HttpRequest req, HttpResponse resp)
        {
            byte[] body = resp.Body ?? new byte[0];
            StringBuilder sb = new StringBuilder(256);
            string reason = Reason(resp.Status);
            sb.Append("HTTP/1.1 ").Append(resp.Status).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(resp.ContentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            if (resp.NoCache) sb.Append("Cache-Control: no-store, no-cache, must-revalidate\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("X-Frame-Options: DENY\r\n");
            sb.Append("Referrer-Policy: no-referrer\r\n");
            sb.Append("Content-Security-Policy: default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n");
            if (!string.IsNullOrEmpty(resp.DownloadName))
                sb.Append("Content-Disposition: attachment; filename=\"").Append(resp.DownloadName.Replace("\"", "")).Append("\"\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] head = Encoding.UTF8.GetBytes(sb.ToString());
            stream.Write(head, 0, head.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 201: return "Created";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 409: return "Conflict";
                case 503: return "Service Unavailable";
                default: return "Error";
            }
        }
    }
}
