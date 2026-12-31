namespace LAdvancedConnect.Core;

/// <summary>
/// Writer for the tinyuz format, which the wireless receivers unpack. Written from the format in
/// github.com/sisong/tinyuz (MIT, HouSisong). It looks back at most 4 KB, like the receivers.
/// </summary>
public static class TinyUz
{
    private const int Window = 4096, MinMatch = 3, MaxMatch = 4096, FarDistance = (1 << 11) + (1 << 9) + (1 << 7) - 1;

    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        var writer = new Writer();
        var last = new Dictionary<int, int>(); // position after which each three bytes were last seen
        var previous = new int[data.Length];
        int Key(ReadOnlySpan<byte> d, int i) => d[i] | d[i + 1] << 8 | d[i + 2] << 16;
        void Remember(ReadOnlySpan<byte> d, int i)
        {
            if (i + MinMatch > d.Length) return;
            previous[i] = last.TryGetValue(Key(d, i), out var p) ? p : -1;
            last[Key(d, i)] = i;
        }
        for (var at = 0; at < data.Length;)
        {
            var (length, distance) = (0, 0);
            if (at + MinMatch <= data.Length && last.TryGetValue(Key(data, at), out var candidate))
                for (var tries = 0; candidate >= 0 && at - candidate <= Window && tries < 64; candidate = previous[candidate], tries++)
                {
                    var n = 0;
                    while (at + n < data.Length && n < MaxMatch && data[candidate + n] == data[at + n]) n++;
                    if (n > length) (length, distance) = (n, at - candidate);
                }
            if (length >= MinMatch) writer.Copy(length, distance);
            else { writer.Byte(data[at]); length = 1; }
            for (var end = at + length; at < end; at++) Remember(data, at);
        }
        return writer.End();
    }

    private sealed class Writer
    {
        private readonly List<byte> code = [0, 0, 0, 0]; // the first four bytes hold the farthest distance used
        private int bitsAt, bits, farthest = 1, lastDistance = 1;
        private bool afterData;

        private void Bit(int value)
        {
            if (bits == 0) { bitsAt = code.Count; code.Add(0); }
            code[bitsAt] |= (byte)(value << bits);
            bits = (bits + 1) % 8;
        }

        private void Number(int value, int group)
        {
            var count = 1;
            for (int size; value >= (size = 1 << count * group); count++) value -= size;
            while (count-- > 0)
            {
                for (var i = 0; i < group; i++) Bit(value >> count * group + i & 1);
                Bit(count > 0 ? 1 : 0);
            }
        }

        public void Byte(byte value) { Bit(1); code.Add(value); afterData = true; }

        public void Copy(int length, int distance)
        {
            var same = afterData && distance == lastDistance;
            Bit(0);
            Number(length - 2 - (!same && distance > FarDistance ? 1 : 0), 1);
            if (afterData) Bit(same ? 1 : 0);
            if (!same)
            {
                var far = distance >= 128;
                var rest = far ? distance - 128 : distance;
                code.Add((byte)(rest & 127 | (far ? 128 : 0)));
                if (far) Number(rest >> 7, 2);
            }
            (afterData, lastDistance, farthest) = (false, distance, Math.Max(farthest, distance));
        }

        public byte[] End()
        {
            Bit(0);
            Number(3, 1);
            if (afterData) Bit(0);
            code.Add(0);
            BitConverter.TryWriteBytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(code), farthest);
            return [.. code];
        }
    }
}
