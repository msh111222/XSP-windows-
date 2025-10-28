using System;
using System.Linq;
using System.Text;

namespace BleControlApp
{
    public static class CommandBuilder
    {
        /// <summary>
        /// 主入口方法：根据输入参数生成最终待发送的完整指令。
        /// </summary>
        public static string GenerateFullCommand(string text, int fontColor, int bgColor, int x, int y)
        {
            // --- 输入参数校验 ---
            if (fontColor < 0 || fontColor > 7)
                throw new ArgumentOutOfRangeException(nameof(fontColor), "字体颜色必须在 0-7 之间。");
            if (bgColor < 0 || bgColor > 7)
                throw new ArgumentOutOfRangeException(nameof(bgColor), "背景颜色必须在 0-7 之间。");
            if (x < 0 || x > 159)
                throw new ArgumentOutOfRangeException(nameof(x), "X 坐标必须在 0-159 之间。");
            if (y < 0 || y > 79)
                throw new ArgumentOutOfRangeException(nameof(y), "Y 坐标必须在 0-79 之间。");

            // --- 步骤1: 文本转 GBK 编码 ---
            var gbkBytes = ConvertTextToGbkBytes(text);
            string gbkHexString = BitConverter.ToString(gbkBytes).Replace("-", "");

            // --- 步骤2: 组包 ---
            // 【最终修正】根据你的正确指令反推，"字节总数" = 指令体(6+N字节) + 校验和(2字节)
            int totalBytesCount = 6 + gbkBytes.Length + 2;

            // 长度限制检查 (基于协议字段值)
            // 协议本身要求指令总长度(不含01和长度本身)在9-28字节
            if (totalBytesCount < 9 || totalBytesCount > 28)
            {
                throw new ArgumentException($"指令协议长度 ({totalBytesCount}) 超出限制，请缩短文本。");
            }

            // 拼接除校验和外的所有部分
            var sb = new StringBuilder();
            sb.Append("01");
            sb.Append(totalBytesCount.ToString("X2"));
            sb.Append("06");
            sb.Append(fontColor.ToString("X2"));
            sb.Append(bgColor.ToString("X2"));
            sb.Append(x.ToString("X2"));
            sb.Append(y.ToString("X2"));
            sb.Append(gbkHexString);
            sb.Append("00");

            string commandWithoutChecksum = sb.ToString();

            // --- 步骤3: 计算校验和 ---
            // 因为 commandWithoutChecksum 中的字节总数已正确，所以校验和也会正确
            string checksum = CalculateChecksum(commandWithoutChecksum);

            // 返回最终的完整指令
            return commandWithoutChecksum + checksum;
        }

        private static byte[] ConvertTextToGbkBytes(string text)
        {
            var gbkEncoder = Encoding.GetEncoding("GBK", new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?"));
            return gbkEncoder.GetBytes(text);
        }

        private static string CalculateChecksum(string commandHex)
        {
            byte[] commandBytes = HexStringToByteArray(commandHex);
            int sum = commandBytes.Sum(b => b);
            ushort checksumValue = (ushort)(sum & 0xFFFF);

            byte highByte = (byte)(checksumValue >> 8);
            byte lowByte = (byte)(checksumValue & 0xFF);
            return $"{highByte:X2}{lowByte:X2}";
        }

        public static byte[] HexStringToByteArray(string hex)
        {
            hex = hex.Replace(" ", "").Replace("-", "");
            if (hex.Length % 2 != 0) throw new FormatException("十六进制字符串的字符数必须是偶数。");

            byte[] arr = new byte[hex.Length >> 1];
            for (int i = 0; i < arr.Length; ++i)
            {
                arr[i] = (byte)((GetHexVal(hex[i * 2]) << 4) + (GetHexVal(hex[i * 2 + 1])));
            }
            return arr;
        }

        private static int GetHexVal(char hex)
        {
            int val = (int)hex;
            if (val >= '0' && val <= '9') return val - '0';
            if (val >= 'a' && val <= 'f') return val - 'a' + 10;
            if (val >= 'A' && val <= 'F') return val - 'A' + 10;
            throw new FormatException("字符串中包含非十六进制字符。");
        }
    }
}