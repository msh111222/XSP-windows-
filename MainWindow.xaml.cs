using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace BleControlApp
{
    public partial class MainWindow : Window
    {
        private readonly BluetoothLEAdvertisementWatcher _watcher;
        private BluetoothLEDevice? _connectedDevice;
        private GattCharacteristic? _writeCharacteristic;
        private GattCharacteristic? _notifyCharacteristic;

        public ObservableCollection<BleDevice> FoundDevices { get; } = new();

        public class BleDevice
        {
            public string Name { get; set; } = string.Empty;
            public string Address { get; set; } = string.Empty;
            public ulong BluetoothAddress { get; set; }
        }

        private const string SERVICE_UUID = "0000fff0-0000-1000-8000-00805f9b34fb";
        private const string CHARACTERISTIC_UUID_TX = "0000fff2-0000-1000-8000-00805f9b34fb";
        private const string CHARACTERISTIC_UUID_RX = "0000fff1-0000-1000-8000-00805f9b34fb";

        public MainWindow()
        {
            InitializeComponent();

            // 注册编码提供程序以支持 GBK
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            DeviceListView.ItemsSource = FoundDevices;
            _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            _watcher.Received += Watcher_Received;
            _watcher.Stopped += Watcher_Stopped;
        }

        #region 扫描逻辑
        private void ScanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) _watcher.Stop();
            else
            {
                FoundDevices.Clear();
                _watcher.Start();
                ScanStatusText.Text = "正在扫描...";
                ScanButton.Content = "停止扫描";
            }
        }

        private void Watcher_Received(BluetoothLEAdvertisementWatcher s, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (string.IsNullOrEmpty(args.Advertisement.LocalName)) return;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (FoundDevices.All(d => d.BluetoothAddress != args.BluetoothAddress))
                    FoundDevices.Add(new BleDevice
                    {
                        Name = args.Advertisement.LocalName,
                        BluetoothAddress = args.BluetoothAddress,
                        Address = FormatBluetoothAddress(args.BluetoothAddress)
                    });
            });
        }

        private void Watcher_Stopped(BluetoothLEAdvertisementWatcher s, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                ScanStatusText.Text = "已停止";
                ScanButton.Content = "开始扫描";
            });
        }

        private string FormatBluetoothAddress(ulong address) =>
            string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}",
            (address >> 40) & 0xFF, (address >> 32) & 0xFF, (address >> 24) & 0xFF,
            (address >> 16) & 0xFF, (address >> 8) & 0xFF, address & 0xFF);
        #endregion

        #region 连接与断开逻辑
        private async void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            if (_connectedDevice != null) { await DisconnectDeviceAsync(); return; }

            var selectedDevice = DeviceListView.SelectedItem as BleDevice;
            if (selectedDevice == null) { MessageBox.Show("请先选择一个设备！"); return; }

            if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) _watcher.Stop();

            UpdateConnectionStatus("正在连接...");
            try
            {
                _connectedDevice = await BluetoothLEDevice.FromBluetoothAddressAsync(selectedDevice.BluetoothAddress);
                if (_connectedDevice == null) throw new Exception("无法找到设备。");

                _connectedDevice.ConnectionStatusChanged += Device_ConnectionStatusChanged;
                var servicesResult = await _connectedDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                if (servicesResult.Status != GattCommunicationStatus.Success) throw new Exception($"获取服务失败: {servicesResult.Status}");

                var targetService = servicesResult.Services.FirstOrDefault(s => s.Uuid == new Guid(SERVICE_UUID));
                if (targetService == null) throw new Exception("找不到指定的串口服务 (0xFFF0)。");

                var characteristicsResult = await targetService.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                if (characteristicsResult.Status != GattCommunicationStatus.Success) throw new Exception($"获取特征失败: {characteristicsResult.Status}");

                _writeCharacteristic = characteristicsResult.Characteristics.FirstOrDefault(c => c.Uuid == new Guid(CHARACTERISTIC_UUID_TX));
                _notifyCharacteristic = characteristicsResult.Characteristics.FirstOrDefault(c => c.Uuid == new Guid(CHARACTERISTIC_UUID_RX));

                if (_writeCharacteristic == null || _notifyCharacteristic == null) throw new Exception("找不到指定的读(FFF1)/写(FFF2)特征。");

                UpdateConnectionStatus("连接成功，设置通知...");
                var status = await _notifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
                if (status == GattCommunicationStatus.Success)
                {
                    _notifyCharacteristic.ValueChanged += Characteristic_ValueChanged;
                    UpdateConnectionStatus("设备已就绪！");
                }
                else throw new Exception("设置通知失败。");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"连接失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                await DisconnectDeviceAsync();
            }
        }

        private void Device_ConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                {
                    UpdateConnectionStatus("连接已断开");
                    await DisconnectDeviceAsync();
                }
            });
        }

        private void Characteristic_ValueChanged(GattCharacteristic s, GattValueChangedEventArgs args)
        {
            var dataReader = DataReader.FromBuffer(args.CharacteristicValue);
            var data = new byte[dataReader.UnconsumedBufferLength];
            dataReader.ReadBytes(data);
            string hexString = BitConverter.ToString(data).Replace("-", " ");
            _ = Dispatcher.InvokeAsync(() => { MessageBox.Show($"收到数据: {hexString}"); });
        }

        private void UpdateConnectionStatus(string status)
        {
            ConnectionStatusText.Text = status;
            bool isConnected = _connectedDevice != null && _connectedDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
            ConnectButton.Content = isConnected ? "断开连接" : "连接设备";
            ScanButton.IsEnabled = !isConnected;
            SendCommandButton.IsEnabled = isConnected;

        }

        private async Task DisconnectDeviceAsync()
        {
            if (_connectedDevice == null) return;

            if (_notifyCharacteristic != null)
            {
                try
                {
                    var cccdResult = await _notifyCharacteristic.ReadClientCharacteristicConfigurationDescriptorAsync();
                    if (cccdResult.Status == GattCommunicationStatus.Success && cccdResult.ClientCharacteristicConfigurationDescriptor != GattClientCharacteristicConfigurationDescriptorValue.None)
                        await _notifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None);
                    _notifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                }
                catch (Exception) { /* 忽略异常 */ }
            }

            _writeCharacteristic = null;
            _notifyCharacteristic = null;

            if (_connectedDevice != null)
            {
                _connectedDevice.ConnectionStatusChanged -= Device_ConnectionStatusChanged;
                _connectedDevice.Dispose();
                _connectedDevice = null;
            }

            UpdateConnectionStatus("未连接");
        }
        #endregion

        #region 发送逻辑
        private async void SendCommandButton_Click(object sender, RoutedEventArgs e)
        {
            if (_connectedDevice == null || _writeCharacteristic == null)
            {
                MessageBox.Show("设备未连接或写特征无效！", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                string text = CommandTextBox.Text;
                int fontColor = int.Parse(FontColor_TextBox.Text);
                int bgColor = int.Parse(BgColor_TextBox.Text);
                int x = int.Parse(X_TextBox.Text);
                int y = int.Parse(Y_TextBox.Text);

                if (fontColor < 0 || fontColor > 7 || bgColor < 0 || bgColor > 7 || x < 0 || x > 159 || y < 0 || y > 79)
                {
                    MessageBox.Show("参数超出范围！\n字体/背景色 (0-7)\nX (0-159), Y (0-79)", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string finalCommandHex = CommandBuilder.GenerateFullCommand(text, fontColor, bgColor, x, y);

                MessageBox.Show($"将要发送的指令：\n{finalCommandHex}", "指令预览");

                byte[] dataToSend = CommandBuilder.HexStringToByteArray(finalCommandHex);

                GattCommunicationStatus status = await _writeCharacteristic.WriteValueAsync(
                    dataToSend.AsBuffer(),
                    GattWriteOption.WriteWithResponse);

                if (status != GattCommunicationStatus.Success)
                {
                    MessageBox.Show($"发送失败，状态: {status}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (FormatException)
            {
                MessageBox.Show("输入参数格式错误，请检查颜色和坐标是否为有效数字。", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show($"指令构建失败: {ex.Message}", "逻辑错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"发送时发生未知错误: {ex.Message}", "未知错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion
    }
}