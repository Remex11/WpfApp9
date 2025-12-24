using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MultiProtocolChat
{
    public partial class MainWindow : Window
    {
        private const int TCP_BUFFER_SIZE = 1024;
        private const int UDP_BUFFER_SIZE = 512;

        private TcpClient tcpClient;
        private UdpClient udpClient;
        private NetworkStream tcpStream;
        private Thread receiveThread;
        private Thread udpReceiveThread;

        private string username;
        private bool isConnected = false;
        private IPEndPoint serverEndPoint;
        private IPEndPoint udpServerEndPoint;
        private readonly HttpClient httpClient = new HttpClient();

        private List<string> onlineUsers = new List<string>();

        private ScrollViewer chatScrollViewer;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            txtUsername.Text = $"User_{new Random().Next(1000, 9999)}";

            FindChatScrollViewer();
        }

        private void FindChatScrollViewer()
        {
            if (VisualTreeHelper.GetChildrenCount(txtChat) > 0)
            {
                var border = VisualTreeHelper.GetChild(txtChat, 0) as Border;
                if (border != null && VisualTreeHelper.GetChildrenCount(border) > 0)
                {
                    chatScrollViewer = VisualTreeHelper.GetChild(border, 0) as ScrollViewer;
                }
            }

            if (chatScrollViewer == null)
            {
                var border = new Border();
                chatScrollViewer = new ScrollViewer();
                chatScrollViewer.Content = txtChat;
                border.Child = chatScrollViewer;

                var parent = txtChat.Parent as Panel;
                if (parent != null)
                {
                    int index = parent.Children.IndexOf(txtChat);
                    parent.Children.RemoveAt(index);
                    parent.Children.Insert(index, border);
                }
            }
        }


        private async void btnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (isConnected) return;

            try
            {
                username = txtUsername.Text.Trim();
                if (string.IsNullOrEmpty(username))
                {
                    MessageBox.Show("Введите имя пользователя");
                    return;
                }

                string ip = txtServerIP.Text;
                int tcpPort = int.Parse(txtTcpPort.Text);
                int udpPort = int.Parse(txtUdpPort.Text);
                int httpPort = int.Parse(txtHttpPort.Text);

                serverEndPoint = new IPEndPoint(IPAddress.Parse(ip), tcpPort);
                udpServerEndPoint = new IPEndPoint(IPAddress.Parse(ip), udpPort);

                tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(ip, tcpPort);
                tcpStream = tcpClient.GetStream();

                byte[] nameData = Encoding.UTF8.GetBytes($"NAME:{username}");
                await tcpStream.WriteAsync(nameData, 0, nameData.Length);

                udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, udpPort + 1000));

                SendUdpNotification($"{username}:ONLINE");

                isConnected = true;
                UpdateUIForConnection(true);
                AddMessageToChat("✓ Подключено к серверу");

                receiveThread = new Thread(ReceiveTcpMessages);
                receiveThread.IsBackground = true;
                receiveThread.Start();

                udpReceiveThread = new Thread(ReceiveUdpNotifications);
                udpReceiveThread.IsBackground = true;
                udpReceiveThread.Start();

                UpdateStatus("Подключен");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка подключения: {ex.Message}");
                Disconnect();
            }
        }

        private void ReceiveTcpMessages()
        {
            byte[] buffer = new byte[TCP_BUFFER_SIZE];

            try
            {
                while (isConnected && tcpClient?.Connected == true)
                {
                    int bytesRead = tcpStream.Read(buffer, 0, buffer.Length);
                    if (bytesRead > 0)
                    {
                        string message = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                        if (message.StartsWith("USERS:"))
                        {

                            string usersData = message.Substring(6);
                            UpdateOnlineUsersList(usersData);
                        }
                        else if (message.StartsWith("STATS:"))
                        {
                            string stats = message.Substring(6);
                            ShowStatsNotification(stats);
                        }
                        else
                        {
                            Dispatcher.Invoke(() =>
                            {
                                AddMessageToChat(message);
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (isConnected)
                {
                    Dispatcher.Invoke(() =>
                    {
                        AddMessageToChat($"✗ Ошибка приема: {ex.Message}");
                    });
                }
            }
        }

        private async void btnSend_Click(object sender, RoutedEventArgs e)
        {
            await SendMessage();
        }

        private async void txtMessage_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                await SendMessage();
            }
        }

        private async Task SendMessage()
        {
            if (!isConnected || string.IsNullOrWhiteSpace(txtMessage.Text))
                return;

            try
            {
                string message = $"{username}: {txtMessage.Text}";
                byte[] data = Encoding.UTF8.GetBytes(message);
                await tcpStream.WriteAsync(data, 0, data.Length);

                txtMessage.Clear();
                txtMessage.Focus();
            }
            catch (Exception ex)
            {
                AddMessageToChat($"✗ Ошибка отправки: {ex.Message}");
            }
        }

        private void SendUdpNotification(string notification)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(notification);
                udpClient.Send(data, data.Length, udpServerEndPoint);
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    AddMessageToChat($"✗ UDP ошибка: {ex.Message}");
                });
            }
        }

        private void ReceiveUdpNotifications()
        {
            IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);

            try
            {
                while (isConnected)
                {
                    byte[] data = udpClient.Receive(ref remoteEndPoint);
                    string notification = Encoding.UTF8.GetString(data);
                    string[] parts = notification.Split(':');
                    if (parts.Length >= 2)
                    {
                        string user = parts[0];
                        string action = parts[1];

                        Dispatcher.Invoke(() =>
                        {
                            if (action == "ONLINE")
                            {
                                if (!onlineUsers.Contains(user))
                                {
                                    onlineUsers.Add(user);
                                    UpdateOnlineUsersDisplay();
                                    AddMessageToChat($"🟢 {user} подключился");
                                }
                            }
                            else if (action == "OFFLINE")
                            {
                                if (onlineUsers.Contains(user))
                                {
                                    onlineUsers.Remove(user);
                                    UpdateOnlineUsersDisplay();
                                    AddMessageToChat($"🔴 {user} отключился");
                                }
                            }
                        });
                    }
                }
            }
            catch (SocketException)
            {

            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    AddMessageToChat($"✗ Ошибка UDP: {ex.Message}");
                });
            }
        }


        private async void btnWeather_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Сначала подключитесь к серверу");
                return;
            }

            try
            {
                UpdateStatus("Получение погоды...");
                string weatherInfo = await GetWeatherAsync();

                string message = $"{username} [Погода]: {weatherInfo}";
                byte[] data = Encoding.UTF8.GetBytes(message);
                await tcpStream.WriteAsync(data, 0, data.Length);

                UpdateStatus("Готов");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка получения погоды: {ex.Message}");
                UpdateStatus("Ошибка");
            }
        }

        private async Task<string> GetWeatherAsync()
        {
            try
            {
                // Реальный API 
                // string apiKey = "your_api_key_here";
                // string city = "Moscow";
                // string url = $"http://api.openweathermap.org/data/2.5/weather?q={city}&appid={apiKey}&units=metric&lang=ru";

                await Task.Delay(500);

                string[] weatherTypes = { "☀️ Солнечно, +22°C", "🌧️ Дождь, +15°C", "⛅ Облачно, +18°C",
                                         "❄️ Снег, -5°C", "🌤️ Переменная облачность, +20°C" };
                Random random = new Random();
                return weatherTypes[random.Next(weatherTypes.Length)];
            }
            catch
            {
                return "🌡️ Погода: информация недоступна";
            }
        }

        private async void btnGetStats_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Сначала подключитесь к серверу");
                return;
            }

            try
            {
                string ip = txtServerIP.Text;
                int httpPort = int.Parse(txtHttpPort.Text);
                string url = $"http://{ip}:{httpPort}/api/chat/stats";

                HttpResponseMessage response = await httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    var stats = JsonSerializer.Deserialize<ChatStats>(json);

                    string statsMessage = $"📊 Статистика чата:\n" +
                                         $"👥 Пользователей онлайн: {stats.OnlineUsers}\n" +
                                         $"💬 Всего сообщений: {stats.TotalMessages}\n" +
                                         $"🕐 Время работы: {stats.Uptime} минут";

                    MessageBox.Show(statsMessage, "Статистика", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show("Не удалось получить статистику", "Ошибка",
                                  MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}", "Ошибка",
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private void AddMessageToChat(string message)
        {
            Dispatcher.Invoke(() =>
            {
                txtChat.Text += $"{DateTime.Now:HH:mm:ss} - {message}\n";

                if (chatScrollViewer != null)
                {
                    chatScrollViewer.ScrollToEnd();
                }
                else
                {
                    txtChat.Focus();
                    txtChat.CaretIndex = txtChat.Text.Length;
                    txtChat.ScrollToEnd();
                }
            });
        }

        private void UpdateOnlineUsersList(string usersData)
        {
            Dispatcher.Invoke(() =>
            {
                onlineUsers.Clear();
                if (!string.IsNullOrEmpty(usersData))
                {
                    var users = usersData.Split(',');
                    foreach (var user in users)
                    {
                        if (!string.IsNullOrEmpty(user))
                            onlineUsers.Add(user.Trim());
                    }
                }
                UpdateOnlineUsersDisplay();
            });
        }

        private void UpdateOnlineUsersDisplay()
        {
            Dispatcher.Invoke(() =>
            {
                txtOnlineCount.Text = $"Онлайн: {onlineUsers.Count}";
                lstUsers.Items.Clear();
                foreach (var user in onlineUsers)
                {
                    lstUsers.Items.Add(user);
                }
            });
        }

        private void ShowStatsNotification(string stats)
        {
            Dispatcher.Invoke(() =>
            {
                AddMessageToChat($"📊 Статистика: {stats}");
            });
        }

        private void UpdateUIForConnection(bool connected)
        {
            Dispatcher.Invoke(() =>
            {
                btnConnect.IsEnabled = !connected;
                btnDisconnect.IsEnabled = connected;
                txtUsername.IsEnabled = !connected;
                txtServerIP.IsEnabled = !connected;
                txtTcpPort.IsEnabled = !connected;
                txtUdpPort.IsEnabled = !connected;
                txtHttpPort.IsEnabled = !connected;
                btnSend.IsEnabled = connected;
                txtMessage.IsEnabled = connected;
                btnWeather.IsEnabled = connected;
                btnGetStats.IsEnabled = connected;

                if (!connected)
                {
                    onlineUsers.Clear();
                    UpdateOnlineUsersDisplay();
                }
            });
        }

        private void UpdateStatus(string status)
        {
            Dispatcher.Invoke(() =>
            {
                txtStatus.Text = status;
            });
        }

        private void btnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            Disconnect();
        }

        private void Disconnect()
        {
            try
            {
                isConnected = false;

                if (udpClient != null)
                {
                    SendUdpNotification($"{username}:OFFLINE");
                }

                tcpStream?.Close();
                tcpClient?.Close();
                udpClient?.Close();

                receiveThread?.Join(1000);
                udpReceiveThread?.Join(1000);

                UpdateUIForConnection(false);
                AddMessageToChat("✗ Отключено от сервера");
                UpdateStatus("Отключен");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка отключения: {ex.Message}");
            }
        }

        private void btnClearChat_Click(object sender, RoutedEventArgs e)
        {
            txtChat.Text = string.Empty;
        }

        private class ChatStats
        {
            public int OnlineUsers { get; set; }
            public int TotalMessages { get; set; }
            public int Uptime { get; set; }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            Disconnect();
            base.OnClosing(e);
        }
    }
}