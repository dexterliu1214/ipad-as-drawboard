using System.Buffers.Binary;

namespace iPadDrawboard.Host.Models;

public enum PenEventType : byte
{
    Leave = 0,
    Hover = 1,
    Down = 2,
    Move = 3,
    Up = 4
}

[Flags]
public enum PenPacketFlags : byte
{
    None = 0,
    Eraser = 1 << 0,
    Barrel = 1 << 1
}

public readonly record struct PenPacket(
    PenEventType EventType,
    PenPacketFlags Flags,
    float X,
    float Y,
    float Pressure,
    short TiltX,
    short TiltY)
{
    public const byte PacketTypeSingle = 0x01;
    public const byte PacketTypeBatch = 0x02;
    public const byte PacketTypePing = 0x10;
    public const byte PacketTypePong = 0x11;

    // Header (1 byte packetType) + 19 bytes payload = 20 bytes
    public const int PayloadSize = 19;
    public const int SinglePacketSize = 1 + PayloadSize;

    public static bool TryParsePayload(ReadOnlySpan<byte> payload, out PenPacket packet)
    {
        if (payload.Length < PayloadSize)
        {
            packet = default;
            return false;
        }

        var eventType = (PenEventType)payload[0];
        var flags = (PenPacketFlags)payload[1];
        // payload[2] is reserved
        float x = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(3, 4));
        float y = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(7, 4));
        float pressure = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(11, 4));
        short tiltX = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(15, 2));
        short tiltY = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(17, 2));

        // Guard against NaN/Infinity from malformed frames
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(pressure))
        {
            packet = default;
            return false;
        }

        packet = new PenPacket(
            eventType,
            flags,
            Math.Clamp(x, 0f, 1f),
            Math.Clamp(y, 0f, 1f),
            Math.Clamp(pressure, 0f, 1f),
            Math.Clamp(tiltX, (short)-90, (short)90),
            Math.Clamp(tiltY, (short)-90, (short)90));

        return true;
    }
}
