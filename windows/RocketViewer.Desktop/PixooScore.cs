namespace RocketViewer;

internal readonly record struct PixooScore(int Blue, int Orange, bool Final)
{
    // Five rows of three pixels per digit, most significant row first.
    private static readonly int[] Digits =
    [
        0b111_101_101_101_111, 0b010_110_010_010_111, 0b111_001_111_100_111,
        0b111_001_111_001_111, 0b101_101_111_001_001, 0b111_100_111_001_111,
        0b111_100_111_101_111, 0b111_001_010_010_010, 0b111_101_111_101_111,
        0b111_101_111_001_111
    ];

    internal const int Steps = 10;

    internal IEnumerable<byte[]> AnimationFrom(PixooScore? previous)
    {
        if (previous is not { Final: false } old) yield break;
        int color = Final ? Blue.CompareTo(Orange) switch { 1 => 1, -1 => 2, _ => 0 }
            : Blue == old.Blue + 1 && Orange == old.Orange ? 1
            : Orange == old.Orange + 1 && Blue == old.Blue ? 2 : 0;
        if (color == 0) yield break;
        for (int step = 0; step < Steps; step++) yield return Frame(step, color);
    }

    internal byte[] Frame() => Frame(-1, 0);

    private byte[] Frame(int step, int colorIndex)
    {
        // Divoom 0x44, single 0xAA frame, four RGB colors and 64 packed bytes.
        byte[] packet = new byte[94];
        byte[] header = [1, 90, 0, 0x44, 0, 10, 10, 4, 0xaa, 83, 0, 0, 0, 0, 4,
                         0,0,0, 0,100,255, 255,90,0, 255,255,255];
        header.CopyTo(packet, 0);
        void Pixel(int x, int y, int color) =>
            packet[27 + y * 4 + x / 4] |= (byte)(color << (2 * (x % 4)));

        void Number(int value, int y, int color)
        {
            string digits = Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (digits.Length > 4) digits = "9999";
            int left = (16 - (digits.Length * 4 - 1)) / 2;
            foreach (char d in digits)
            {
                for (int i = 0; i < 15; i++)
                    if ((Digits[d - '0'] & (1 << (14 - i))) != 0)
                        Pixel(left + i % 3, y + i / 3, color);
                left += 4;
            }
        }
        if (step >= 0 && Final)
        {
            // Raise the cup, then let it settle while the confetti falls.
            int top = step switch { 0 => 6, 1 => 4, 2 => 2, 3 => 1, _ => 2 };
            string[] cup = ["..########..","###*########","#.#*######.#","#.########.#",
                            ".##########.","...######...","....####....",".....##.....",
                            ".....##.....","....####....","...######..."];
            for (int row = 0; row < cup.Length && top + row < 16; row++)
                for (int x = 0; x < cup[row].Length; x++)
                    if (cup[row][x] != '.') Pixel(x + 2, top + row, cup[row][x] == '*' ? 3 : colorIndex);
            for (int i = 0; i < 8; i++)
                Pixel(i < 4 ? i % 2 : 14 + i % 2, (i * 5 + step * 2) % 16, i % 2 == 0 ? 3 : colorIndex);
        }
        else
        {
            Number(Blue, 1, 1);
            Number(Orange, 10, 2);
            for (int x = 2; x < 14; x++)
                Pixel(x, 7, Final && Blue != Orange ? (Blue > Orange ? 1 : 2) : 3);
            if (step >= 0 && Blue < 100 && Orange < 100)
            {
                for (int side = 0; side < 2; side++)
                    for (int i = 0; i < 6; i++)
                    {
                        int age = step - i % 3;
                        if (age < 0) continue;
                        int y = 15 - age * (3 + i % 2) + age * age / 3;
                        int x = (i + age / 3) % 4;
                        Pixel(side == 0 ? x : 15 - x, y, i == 0 ? 3 : colorIndex);
                    }
            }
        }
        int sum = packet.Skip(1).Sum(b => (int)b);
        packet[91] = (byte)sum;
        packet[92] = (byte)(sum >> 8);
        packet[93] = 2;
        return packet;
    }

    internal static byte[] Brightness(int percent)
    {
        byte level = (byte)Math.Clamp(percent, 1, 100);
        return [1, 4, 0, 0x74, level, (byte)(120 + level), 0, 2];
    }
}
