using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MultiProtocolChat.Server
{
    class Program
    {
        class ClientInfo
        {
            public TcpClient TcpClient { get; set; }
            public NetworkStream Stream { get; set; }
            public string Username { get; set; }
            public IPEndPoint UdpEndPoint { get; set; }
        }

        class ChatStatistics
        {
            public int TotalMessages { get; set; }
            public DateTime StartTime { get; set; }
            public List<string> MessageHistory { get; set; } = new List<string>();
        }

        private static TcpListener tcpListener;
        private static UdpClient udpListener;
        private static readonly List<ClientInfo> clients = new List<ClientInfo>();
        private static readonly ChatStatistics stats = new ChatStatistics();
        private static readonly object lockObject = new object();

        private const int TCP_PORT = 8888;
        private const int UDP_PORT = 8889;
        private const int HTTP_PORT = 8080;
        private const int BUFFER_SIZE = 1024;

        static async Task Main(string[] args)
        {
            Console.Title = "Multi-Protocol Chat Server";
            Console.WriteLine("=== Запуск мультипротокольного чат-сервера ===\n");

            Task tcpTask = Task.Run(StartTcpServer);

            Task udpTask = Task.Run(StartUdpServer);

            Task httpTask = Task.Run(StartHttpServer);

            stats.StartTime = DateTime.Now;

            Console.WriteLine("Сервер запущен и ожидает подключений...");
            Console.WriteLine($"TCP порт: {TCP_PORT}");
            Console.WriteLine($"UDP порт: {UDP_PORT}");
            Console.WriteLine($"HTTP порт: {HTTP_PORT}");
            Console.WriteLine("\nКоманды:");
            Console.WriteLine("/stats - показать статистику");
            Console.WriteLine("/users - показать пользователей");
            Console.WriteLine("/stop - остановить сервер");

            while (true)
            {
                string command = Console.ReadLine();
                switch (command?.ToLower())
                {
                    case "/stats":
                        ShowStatistics();
                        break;
                    case "/users":
                        ShowOnlineUsers();
                        break;
                    case "/stop":
                        StopServer();
                        return;
                }
            }
        }

        static async Task StartTcpServer()
        {
            try
            {
                tcpListener = new TcpListener(IPAddress.Any, TCP_PORT);
                tcpListener.Start();

                while (true)
                {
                    TcpClient tcpClient = await tcpListener.AcceptTcpClientAsync();
                    _ = Task.Run(() => HandleTcpClient(tcpClient));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"TCP Server Error: {ex.Message}");
            }
        }

        static async Task HandleTcpClient(TcpClient tcpClient)
        {
            ClientInfo clientInfo = null;

            try
            {
                NetworkStream stream = tcpClient.GetStream();
                byte[] buffer = new byte[BUFFER_SIZE];

                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                string initialData = Encoding.UTF8.GetString(buffer, 0, bytesRead);

                if (!initialData.StartsWith("NAME:"))
                {
                    tcpClient.Close();
                    return;
                }

                string username = initialData.Substring(5);

                clientInfo = new ClientInfo
                {
                    TcpClient = tcpClient,
                    Stream = stream,
                    Username = username
                };

                lock (lockObject)
                {
                    clients.Add(clientInfo);
                }

                Console.WriteLine($"[TCP] {username} подключился");

                SendUserListToAll();

                string welcomeMessage = $"Сервер: Добро пожаловать, {username}!";
                await SendTcpMessage(welcomeMessage, clientInfo);

                SendUdpNotification($"{username}:ONLINE");

                while (tcpClient.Connected)
                {
                    bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                    if (bytesRead == 0) break;

                    string message = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                    Console.WriteLine($"[{username}] {message}");

                    lock (lockObject)
                    {
                        stats.TotalMessages++;
                        stats.MessageHistory.Add($"{DateTime.Now}: {username}: {message}");

                        if (stats.MessageHistory.Count > 1000)
                            stats.MessageHistory.RemoveAt(0);
                    }

                    await BroadcastTcpMessage(message, clientInfo);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка обработки клиента: {ex.Message}");
            }
            finally
            {
                if (clientInfo != null)
                {
                    lock (lockObject)
                    {
                        clients.Remove(clientInfo);
                    }

                    if (!string.IsNullOrEmpty(clientInfo.Username))
                    {
                        Console.WriteLine($"[TCP] {clientInfo.Username} отключился");
                        SendUdpNotification($"{clientInfo.Username}:OFFLINE");
                        SendUserListToAll();
                    }

                    tcpClient.Close();
                }
            }
        }

        static async Task SendTcpMessage(string message, ClientInfo recipient)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(message);
                await recipient.Stream.WriteAsync(data, 0, data.Length);
            }
            catch
            {

            }
        }

        static async Task BroadcastTcpMessage(string message, ClientInfo sender)
        {
            List<ClientInfo> clientsCopy;
            lock (lockObject)
            {
                clientsCopy = new List<ClientInfo>(clients);
            }

            foreach (var client in clientsCopy)
            {
                if (client != sender && client.TcpClient.Connected)
                {
                    try
                    {
                        byte[] data = Encoding.UTF8.GetBytes(message);
                        await client.Stream.WriteAsync(data, 0, data.Length);
                    }
                    catch
                    {

                    }
                }
            }
        }

        static void SendUserListToAll()
        {
            string usersList = GetOnlineUsersList();
            byte[] data = Encoding.UTF8.GetBytes($"USERS:{usersList}");

            List<ClientInfo> clientsCopy;
            lock (lockObject)
            {
                clientsCopy = new List<ClientInfo>(clients);
            }

            foreach (var client in clientsCopy)
            {
                if (client.TcpClient.Connected)
                {
                    try
                    {
                        client.Stream.Write(data, 0, data.Length);
                    }
                    catch
                    {

                    }
                }
            }
        }

        static string GetOnlineUsersList()
        {
            lock (lockObject)
            {
                return string.Join(",", clients.Select(c => c.Username));
            }
        }

        // ==================== ЗАДАНИЕ 3: UDP Сервер ====================
        static async Task StartUdpServer()
        {
            try
            {
                udpListener = new UdpClient(UDP_PORT);
                Console.WriteLine($"[UDP] Сервер запущен на порту {UDP_PORT}");

                while (true)
                {
                    UdpReceiveResult result = await udpListener.ReceiveAsync();
                    string notification = Encoding.UTF8.GetString(result.Buffer);

                    Console.WriteLine($"[UDP] Получено: {notification} от {result.RemoteEndPoint}");
                    string[] parts = notification.Split(':');
                    if (parts.Length >= 2)
                    {
                        string username = parts[0];

                        lock (lockObject)
                        {
                            var client = clients.FirstOrDefault(c => c.Username == username);
                            if (client != null)
                            {
                                client.UdpEndPoint = result.RemoteEndPoint;
                            }
                        }
                        BroadcastUdpNotification(notification, result.RemoteEndPoint);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"UDP Server Error: {ex.Message}");
            }
        }

        static void BroadcastUdpNotification(string notification, IPEndPoint senderEndpoint)
        {
            lock (lockObject)
            {
                foreach (var client in clients)
                {
                    if (client.UdpEndPoint != null &&
                        !client.UdpEndPoint.Equals(senderEndpoint))
                    {
                        try
                        {
                            byte[] data = Encoding.UTF8.GetBytes(notification);
                            udpListener.Send(data, data.Length, client.UdpEndPoint);
                        }
                        catch
                        {

                        }
                    }
                }
            }
        }

        static void SendUdpNotification(string notification)
        {
            lock (lockObject)
            {
                foreach (var client in clients)
                {
                    if (client.UdpEndPoint != null)
                    {
                        try
                        {
                            byte[] data = Encoding.UTF8.GetBytes(notification);
                            udpListener.Send(data, data.Length, client.UdpEndPoint);
                        }
                        catch
                        {

                        }
                    }
                }
            }
        }

        static async Task StartHttpServer()
        {
            try
            {
                HttpListener httpListener = new HttpListener();
                httpListener.Prefixes.Add($"http://*:{HTTP_PORT}/");
                httpListener.Start();

                Console.WriteLine($"[HTTP] Сервер запущен на порту {HTTP_PORT}");

                while (true)
                {
                    HttpListenerContext context = await httpListener.GetContextAsync();
                    _ = Task.Run(() => ProcessHttpRequest(context));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"HTTP Server Error: {ex.Message}");
            }
        }

        static void ProcessHttpRequest(HttpListenerContext context)
        {
            try
            {
                string path = context.Request.Url.LocalPath;
                string method = context.Request.HttpMethod;

                Console.WriteLine($"[HTTP] {method} {path}");

                if (path.StartsWith("/api/chat/"))
                {
                    HandleChatApi(context, path, method);
                }
                else
                {
                    SendJsonResponse(context, new { error = "Not found" }, 404);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"HTTP Error: {ex.Message}");
                SendJsonResponse(context, new { error = ex.Message }, 500);
            }
        }

        static void HandleChatApi(HttpListenerContext context, string path, string method)
        {
            if (path == "/api/chat/stats" && method == "GET")
            {
                lock (lockObject)
                {
                    var response = new
                    {
                        OnlineUsers = clients.Count,
                        TotalMessages = stats.TotalMessages,
                        Uptime = (int)(DateTime.Now - stats.StartTime).TotalMinutes,
                        ServerStartTime = stats.StartTime
                    };

                    SendJsonResponse(context, response, 200);
                }
            }
            else if (path == "/api/chat/users" && method == "GET")
            {
                lock (lockObject)
                {
                    var response = new
                    {
                        Users = clients.Select(c => new
                        {
                            Username = c.Username,
                            IP = c.TcpClient.Client.RemoteEndPoint.ToString()
                        }).ToList()
                    };

                    SendJsonResponse(context, response, 200);
                }
            }
            else if (path == "/api/chat/messages" && method == "GET")
            {
                lock (lockObject)
                {
                    var recentMessages = stats.MessageHistory
                        .Skip(Math.Max(0, stats.MessageHistory.Count - 50))
                        .ToList();

                    var response = new
                    {
                        Messages = recentMessages
                    };

                    SendJsonResponse(context, response, 200);
                }
            }
            else
            {
                SendJsonResponse(context, new { error = "Endpoint not found" }, 404);
            }
        }

        static void SendJsonResponse(HttpListenerContext context, object data, int statusCode)
        {
            string json = JsonSerializer.Serialize(data, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            byte[] buffer = Encoding.UTF8.GetBytes(json);

            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = buffer.Length;
            context.Response.OutputStream.Write(buffer, 0, buffer.Length);
            context.Response.OutputStream.Close();
        }

        static void ShowStatistics()
        {
            lock (lockObject)
            {
                Console.WriteLine("\n=== Статистика сервера ===");
                Console.WriteLine($"Пользователей онлайн: {clients.Count}");
                Console.WriteLine($"Всего сообщений: {stats.TotalMessages}");
                Console.WriteLine($"Время работы: {(DateTime.Now - stats.StartTime):hh\\:mm\\:ss}");
                Console.WriteLine($"Размер истории сообщений: {stats.MessageHistory.Count}");
                Console.WriteLine("==========================\n");
            }
        }

        static void ShowOnlineUsers()
        {
            lock (lockObject)
            {
                Console.WriteLine("\n=== Пользователи онлайн ===");
                foreach (var client in clients)
                {
                    Console.WriteLine($"- {client.Username} ({client.TcpClient.Client.RemoteEndPoint})");
                }
                Console.WriteLine("===========================\n");
            }
        }

        static void StopServer()
        {
            Console.WriteLine("\nОстановка сервера...");

            lock (lockObject)
            {
                foreach (var client in clients)
                {
                    try
                    {
                        byte[] data = Encoding.UTF8.GetBytes("Сервер: Сервер останавливается");
                        client.Stream.Write(data, 0, data.Length);
                        client.TcpClient.Close();
                    }
                    catch
                    {

                    }
                }
                clients.Clear();
            }

            tcpListener?.Stop();
            udpListener?.Close();

            Console.WriteLine("Сервер остановлен");
            Thread.Sleep(1000);
            Environment.Exit(0);
        }
    }
}