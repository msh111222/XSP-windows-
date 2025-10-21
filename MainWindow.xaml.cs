using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BleControlApp
{
    public partial class MainWindow : Window
    {
        // 扫描器
        private readonly BluetoothLEAdvertisementWatcher _watcher;

        // 当前连接的蓝牙设备对象
        private BluetoothLEDevice? _connectedDevice;

        // 用于写入数据的特征
        private GattCharacteristic? _writeCharacteristic;
        // 用于接收通知的特征
        private GattCharacteristic? _notifyCharacteristic;

        // UI绑定的设备列表
        public ObservableCollection<BleDevice> FoundDevices { get; } = new();

        public class BleDevice
        {
            public string Name { get; set; } = string.Empty;
            public string Address { get; set; } = string.Empty;
            public ulong BluetoothAddress { get; set; }
        }

        // CH9141 模块的服务和特征 UUID
        private const string SERVICE_UUID = "0000fff0-0000-1000-8000-00805f9b34fb";
        private const string CHARACTERISTIC_UUID_TX = "0000fff2-0000-1000-8000-00805f9b34fb"; // 写特征
        private const string CHARACTERISTIC_UUID_RX = "0000fff1-0000-1000-8000-00805f9b34fb"; // 通知特征

        public MainWindow()
        {
            InitializeComponent();
            DeviceListView.ItemsSource = FoundDevices;

            _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            _watcher.Received += Watcher_Received;
            _watcher.Stopped += Watcher_Stopped;
        }

        #region 扫描逻辑 (之前已实现)
        private void ScanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
            {
                _watcher.Stop();
            }
            else
            {
                FoundDevices.Clear();
                _watcher.Start();
                ScanStatusText.Text = "正在扫描...";
                ScanButton.Content = "停止扫描";
            }
        }

        private void Watcher_Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (string.IsNullOrEmpty(args.Advertisement.LocalName)) return;

            _ = Dispatcher.InvokeAsync(() =>
            {
                if (FoundDevices.All(d => d.BluetoothAddress != args.BluetoothAddress))
                {
                    FoundDevices.Add(new BleDevice
                    {
                        Name = args.Advertisement.LocalName,
                        BluetoothAddress = args.BluetoothAddress,
                        Address = FormatBluetoothAddress(args.BluetoothAddress)
                    });
                }
            });
        }

        private void Watcher_Stopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                ScanStatusText.Text = "已停止";
                ScanButton.Content = "开始扫描";
                if (args.Error != BluetoothError.Success)
                {
                    MessageBox.Show($"扫描停止并出现错误: {args.Error}");
                }
            });
        }

        private string FormatBluetoothAddress(ulong address)
        {
            return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}",
                (address >> 40) & 0xFF, (address >> 32) & 0xFF, (address >> 24) & 0xFF,
                (address >> 16) & 0xFF, (address >> 8) & 0xFF, address & 0xFF);
        }
        #endregion

        #region 连接与断开逻辑 (新增)
        private async void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            // 如果已经连接，则执行断开逻辑
            if (_connectedDevice != null)
            {
                await DisconnectDeviceAsync();
                return;
            }

            // 获取用户在 ListView 中选择的设备
            var selectedDevice = DeviceListView.SelectedItem as BleDevice;
            if (selectedDevice == null)
            {
                MessageBox.Show("请先从列表中选择一个设备！");
                return;
            }

            // 停止扫描，因为连接时扫描会影响性能和稳定性
            if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
            {
                _watcher.Stop();
            }

            UpdateConnectionStatus("正在连接...");

            try
            {
                // 1. 使用选择的设备地址创建 BluetoothLEDevice 对象
                _connectedDevice = await BluetoothLEDevice.FromBluetoothAddressAsync(selectedDevice.BluetoothAddress);

                if (_connectedDevice == null)
                {
                    throw new Exception("无法找到设备。");
                }

                // 注册连接状态变化事件
                _connectedDevice.ConnectionStatusChanged += Device_ConnectionStatusChanged;

                // 2. 获取设备的所有GATT服务
                GattDeviceServicesResult servicesResult = await _connectedDevice.GetGattServicesAsync(BluetoothCacheMode.Uncached);

                if (servicesResult.Status != GattCommunicationStatus.Success)
                {
                    throw new Exception($"获取服务失败: {servicesResult.Status}");
                }

                // 3. 查找我们需要的特定服务 (0xFFF0)
                var targetService = servicesResult.Services.FirstOrDefault(s => s.Uuid == new Guid(SERVICE_UUID));
                if (targetService == null)
                {
                    throw new Exception("在设备上找不到指定的串口服务 (0xFFF0)。");
                }

                // 4. 获取服务下的所有特征
                GattCharacteristicsResult characteristicsResult = await targetService.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                if (characteristicsResult.Status != GattCommunicationStatus.Success)
                {
                    throw new Exception($"获取特征失败: {characteristicsResult.Status}");
                }

                // 5. 查找并保存读/写特征
                _writeCharacteristic = characteristicsResult.Characteristics.FirstOrDefault(c => c.Uuid == new Guid(CHARACTERISTIC_UUID_TX));
                _notifyCharacteristic = characteristicsResult.Characteristics.FirstOrDefault(c => c.Uuid == new Guid(CHARACTERISTIC_UUID_RX));

                if (_writeCharacteristic == null || _notifyCharacteristic == null)
                {
                    throw new Exception("在服务中找不到指定的读(FFF1)/写(FFF2)特征。");
                }

                UpdateConnectionStatus("连接成功，正在设置通知...");

                // 6. 订阅通知！这是接收数据的关键
                GattCommunicationStatus status = await _notifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
                if (status == GattCommunicationStatus.Success)
                {
                    _notifyCharacteristic.ValueChanged += Characteristic_ValueChanged;
                    UpdateConnectionStatus("设备已就绪！");
                }
                else
                {
                    throw new Exception("设置通知失败。");
                }
            }
            catch (Exception ex)
            {
                UpdateConnectionStatus($"连接失败: {ex.Message}");
                await DisconnectDeviceAsync(); // 清理资源
            }
        }

        // 当设备主动断开或连接丢失时触发
        private void Device_ConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                {
                    UpdateConnectionStatus("连接已断开");
                    await DisconnectDeviceAsync(); // 确保所有资源都已清理
                }
            });
        }

        // 当订阅的特征值变化时（即设备发来数据时）触发
        private void Characteristic_ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            // args.CharacteristicValue 是一个 IBuffer，需要转换成 byte[]
            var data = new byte[args.CharacteristicValue.Length];
            Windows.Storage.Streams.DataReader.FromBuffer(args.CharacteristicValue).ReadBytes(data);

            // 将字节数组转换为十六进制字符串以便显示
            string hexString = BitConverter.ToString(data).Replace("-", " ");

            // 在 UI 线程上更新界面
            _ = Dispatcher.InvokeAsync(() =>
            {
                // 这里你可以将数据显示在 TextBox 或其他控件上
                // 为简单起见，我们暂时弹窗显示
                MessageBox.Show($"收到数据: {hexString}");
            });
        }

        // 统一更新连接状态的UI方法
        private void UpdateConnectionStatus(string status)
        {
            ConnectionStatusText.Text = status;
            ConnectButton.Content = (_connectedDevice != null && _connectedDevice.ConnectionStatus == BluetoothConnectionStatus.Connected) ? "断开连接" : "连接设备";
            ScanButton.IsEnabled = (_connectedDevice == null); // 连接时禁用扫描按钮
        }

        // 断开连接并清理资源的辅助方法
        private async Task DisconnectDeviceAsync()
        {
            if (_connectedDevice == null) return;

            // 取消事件订阅
            if (_notifyCharacteristic != null)
            {
                try
                {
                    await _notifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None);
                    _notifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                }
                catch (Exception) { /* 忽略取消订阅时的异常 */ }
                _notifyCharacteristic = null;
            }
            _writeCharacteristic = null;

            _connectedDevice.ConnectionStatusChanged -= Device_ConnectionStatusChanged;
            _connectedDevice.Dispose(); // 释放设备对象
            _connectedDevice = null;

            UpdateConnectionStatus("未连接");
        }
        #endregion
    }
}