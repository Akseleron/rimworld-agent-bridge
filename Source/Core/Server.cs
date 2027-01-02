using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace AgentBridge
{
    /// <summary>Minimal HTTP/1.1 server on a loopback TcpListener. Unlike HttpListener it needs no URL ACL or
    /// admin rights on Windows and behaves the same on Mono and CoreCLR. Connections are kept alive, so a
    /// persistent client (the MCP server) pays the TCP handshake once.</summary>
    internal sealed class Server
    {
        public delegate (int status, string body) Handler(string method, string path, Dictionary<string, string> headers, string body);
        private readonly TcpListener listener;
        private readonly Handler handler;
        private volatile bool running = true;
        private const int MaxConnections = 32;
        private int active;
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        public int Port { get; }

        private Server(TcpListener l, int port, Handler h) { listener = l; Port = port; handler = h; }

        public static Server? Start(int wanted, Handler handler)
        {
            if (wanted < 1 || wanted > IPEndPoint.MaxPort) return null;
            for (int port = wanted; port <= Math.Min(wanted + 9, IPEndPoint.MaxPort); port++)
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                try { l.Start(); }
                catch (SocketException) { continue; }
                var s = new Server(l, port, handler);
                new Thread(s.Accept) { IsBackground = true, Name = "AgentBridge.Accept" }.Start();
                return s;
            }
            return null;
        }

        /// <summary>Stops listening and drops every open connection, so a kept-alive client cannot send more.</summary>
        public void Stop()
        {
            running = false;
            try { listener.Stop(); } catch { }
            lock (clients) { foreach (var c in clients) try { c.Close(); } catch { } clients.Clear(); }
        }

        private void Accept()
        {
            while (running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); } catch { return; }
                // One thread per connection; a runaway client cannot exhaust threads.
                if (System.Threading.Interlocked.Increment(ref active) > MaxConnections) { System.Threading.Interlocked.Decrement(ref active); client.Close(); continue; }
                new Thread(() => { try { Serve(client); } finally { System.Threading.Interlocked.Decrement(ref active); } }) { IsBackground = true, Name = "AgentBridge.Conn" }.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            lock (clients) { if (!running) { client.Close(); return; } clients.Add(client); }
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var connection = new HttpConnection(client.GetStream());
                    while (running)
                    {
                        var request = connection.ReadRequest();
                        if (request == null || !running) return;
                        (int status, string body) response;
                        try { response = handler(request.Method, request.Path, request.Headers, request.Body); }
                        catch (Exception e) { response = (500, Bridge.ErrorJson(e.Message)); }
                        connection.WriteResponse(response.status, response.body, request.KeepAlive);
                        if (!request.KeepAlive) return;
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                catch (Exception e) { Verse.Log.Warning("[AgentBridge] connection dropped: " + e.GetType().Name); }
                finally { lock (clients) clients.Remove(client); }
            }
        }
    }
}
