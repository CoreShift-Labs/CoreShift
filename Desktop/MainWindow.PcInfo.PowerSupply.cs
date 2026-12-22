using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private sealed record FirmwarePowerSupply(string? Model, ushort? InputMillivolts);

    private static List<FirmwarePowerSupply> ReadFirmwarePowerSupplies()
    {
        const uint rawSmbios = 0x52534D42; // 'RSMB'
        uint size = GetSystemFirmwareTable(rawSmbios, 0, null, 0);
        if (size < 8)
            return [];

        var buffer = new byte[size];
        uint read = GetSystemFirmwareTable(rawSmbios, 0, buffer, size);
        return read >= 8 && read <= size ? ParseFirmwarePowerSupplies(buffer.AsSpan(0, (int)read)) : [];
    }

    private static List<FirmwarePowerSupply> ParseFirmwarePowerSupplies(ReadOnlySpan<byte> buffer)
    {
        const int rawSmbiosHeaderLength = 8;
        if (buffer.Length < rawSmbiosHeaderLength)
            return [];

        uint tableLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        if (tableLength > buffer.Length - rawSmbiosHeaderLength)
            return [];

        var table = buffer.Slice(rawSmbiosHeaderLength, (int)tableLength);
        var supplies = new List<(string? Model, ushort InputProbe)>();
        var probeVoltages = new Dictionary<ushort, ushort>();
        while (table.Length >= 4 && table[0] != 127)
        {
            int length = table[1];
            if (length < 4 || length > table.Length)
                break;

            int stringLength = table[length..].IndexOf("\0\0"u8);
            if (stringLength < 0)
                break;

            var data = table[..length];
            // SMBIOS type 39 may reference a type 26 input voltage probe by its handle.
            if (data[0] == 39 && length >= 0x10 && (data[0x0E] & 2) != 0)
            {
                var strings = table.Slice(length, stringLength);
                string? model = ReadSmbiosString(strings, data[0x0A]) ?? ReadSmbiosString(strings, data[0x06]);
                string? manufacturer = ReadSmbiosString(strings, data[0x07]);
                ushort inputProbe = length >= 0x12 ? BinaryPrimitives.ReadUInt16LittleEndian(data[0x10..]) : ushort.MaxValue;
                supplies.Add((JoinDetails(manufacturer, model), inputProbe));
            }
            else if (data[0] == 26 && length >= 0x16)
            {
                ushort handle = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                ushort millivolts = BinaryPrimitives.ReadUInt16LittleEndian(data[0x14..]);
                if (handle != ushort.MaxValue && millivolts is not (0 or 0x8000))
                    probeVoltages.TryAdd(handle, millivolts);
            }

            table = table[(length + stringLength + 2)..];
        }

        return supplies.Select(supply => new FirmwarePowerSupply(supply.Model,
                probeVoltages.TryGetValue(supply.InputProbe, out ushort voltage) ? voltage : null))
            .Where(supply => supply.Model is not null || supply.InputMillivolts.HasValue).ToList();
    }

    private static string? ReadSmbiosString(ReadOnlySpan<byte> strings, byte index)
    {
        if (index == 0)
            return null;

        for (int position = 1; position < index; position++)
        {
            int separator = strings.IndexOf((byte)0);
            if (separator < 0)
                return null;
            strings = strings[(separator + 1)..];
        }

        int end = strings.IndexOf((byte)0);
        string value = Encoding.UTF8.GetString(end >= 0 ? strings[..end] : strings).Trim();
        return value.ToUpperInvariant() is "" or "TO BE FILLED BY O.E.M." or "NOT SPECIFIED" or "UNKNOWN" or "N/A" ? null : value;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[]? buffer, uint bufferSize);
}
