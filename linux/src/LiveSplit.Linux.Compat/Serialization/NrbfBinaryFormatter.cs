using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

namespace LiveSplit.Linux.Compat.Serialization;

/// <summary>
/// Safe, zero-dependency MS-NRBF (BinaryFormatter wire format) reader and writer
/// specifically supporting System.Drawing.Font and System.Drawing.Bitmap/Image
/// so Windows LiveSplit .lss and .lsl files round-trip cleanly on Linux .NET 10.
/// </summary>
public static class NrbfDrawingSerializer
{
    private const byte RecordSerializedStreamHeader = 0;
    private const byte RecordClassWithId = 1;
    private const byte RecordSystemClassWithMembers = 2;
    private const byte RecordClassWithMembers = 3;
    private const byte RecordSystemClassWithMembersAndTypes = 4;
    private const byte RecordClassWithMembersAndTypes = 5;
    private const byte RecordBinaryObjectString = 6;
    private const byte RecordBinaryArray = 7;
    private const byte RecordMemberPrimitiveTyped = 8;
    private const byte RecordMemberReference = 9;
    private const byte RecordObjectNull = 10;
    private const byte RecordMessageEnd = 11;
    private const byte RecordBinaryLibrary = 12;
    private const byte RecordObjectNullMultiple256 = 13;
    private const byte RecordObjectNullMultiple = 14;
    private const byte RecordArraySinglePrimitive = 15;
    private const byte RecordArraySingleObject = 16;
    private const byte RecordArraySingleString = 17;

    public static byte[] SerializeFont(Font font)
    {
        if (font == null) throw new ArgumentNullException(nameof(font));

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // Stream header: rootId=1, headerId=-1, major=1, minor=0
        w.Write(RecordSerializedStreamHeader);
        w.Write(1);
        w.Write(-1);
        w.Write(1);
        w.Write(0);

        // BinaryLibrary (id=2): System.Drawing
        w.Write(RecordBinaryLibrary);
        w.Write(2);
        WriteLengthPrefixedString(w, "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");

        // ClassWithMembersAndTypes (objectId=1): System.Drawing.Font
        w.Write(RecordClassWithMembersAndTypes);
        w.Write(1); // objectId
        WriteLengthPrefixedString(w, "System.Drawing.Font");
        w.Write(4); // memberCount
        WriteLengthPrefixedString(w, "Name");
        WriteLengthPrefixedString(w, "Size");
        WriteLengthPrefixedString(w, "Style");
        WriteLengthPrefixedString(w, "Unit");

        // Member types: String (1), Primitive (0), Class (4), Class (4)
        w.Write((byte)1); // String
        w.Write((byte)0); // Primitive
        w.Write((byte)4); // Class
        w.Write((byte)4); // Class

        // Additional type info
        w.Write((byte)11); // Single (float)
        WriteLengthPrefixedString(w, "System.Drawing.FontStyle");
        w.Write(2); // libraryId
        WriteLengthPrefixedString(w, "System.Drawing.GraphicsUnit");
        w.Write(2); // libraryId

        w.Write(2); // class libraryId

        // Member values:
        // Name -> BinaryObjectString (id=3)
        w.Write(RecordBinaryObjectString);
        w.Write(3);
        WriteLengthPrefixedString(w, font.Name);

        // Size -> float
        w.Write(font.Size);

        // Style -> inline ClassWithMembersAndTypes (id=-4)
        w.Write(RecordClassWithMembersAndTypes);
        w.Write(-4);
        WriteLengthPrefixedString(w, "System.Drawing.FontStyle");
        w.Write(1);
        WriteLengthPrefixedString(w, "value__");
        w.Write((byte)0); // Primitive
        w.Write((byte)8); // Int32
        w.Write(2);       // libraryId
        w.Write((int)font.Style);

        // Unit -> inline ClassWithMembersAndTypes (id=-5)
        w.Write(RecordClassWithMembersAndTypes);
        w.Write(-5);
        WriteLengthPrefixedString(w, "System.Drawing.GraphicsUnit");
        w.Write(1);
        WriteLengthPrefixedString(w, "value__");
        w.Write((byte)0); // Primitive
        w.Write((byte)8); // Int32
        w.Write(2);       // libraryId
        w.Write((int)font.Unit);

        w.Write(RecordMessageEnd);
        w.Flush();
        return ms.ToArray();
    }

    public static Font DeserializeFont(byte[] data)
    {
        if (data == null || data.Length == 0) return null;

        try
        {
            var parsed = ParseNrbf(data);
            if (parsed.RootClassName != null && parsed.RootClassName.Contains("Font", StringComparison.OrdinalIgnoreCase))
            {
                string name = parsed.GetString("Name") ?? "Noto Sans";
                float size = parsed.GetFloat("Size", 10f);
                var style = (FontStyle)parsed.GetInt("Style", 0);
                var unit = (GraphicsUnit)parsed.GetInt("Unit", (int)GraphicsUnit.Point);
                if (size <= 0f || float.IsNaN(size) || float.IsInfinity(size)) size = 10f;
                return new Font(name, size, style, unit);
            }
        }
        catch { }

        return new Font("Noto Sans", 10f);
    }

    public static byte[] SerializeImage(Image image)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        byte[] pngBytes = image.ToPngBytes();

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // Stream header
        w.Write(RecordSerializedStreamHeader);
        w.Write(1);
        w.Write(-1);
        w.Write(1);
        w.Write(0);

        // BinaryLibrary (id=2)
        w.Write(RecordBinaryLibrary);
        w.Write(2);
        WriteLengthPrefixedString(w, "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");

        // ClassWithMembersAndTypes (objectId=1): System.Drawing.Bitmap
        w.Write(RecordClassWithMembersAndTypes);
        w.Write(1);
        WriteLengthPrefixedString(w, "System.Drawing.Bitmap");
        w.Write(1); // memberCount
        WriteLengthPrefixedString(w, "Data");
        w.Write((byte)7); // PrimitiveArray
        w.Write((byte)2); // Byte
        w.Write(2);       // libraryId

        // Member value: reference to array id=3
        w.Write(RecordMemberReference);
        w.Write(3);

        // ArraySinglePrimitive (objectId=3): byte[]
        w.Write(RecordArraySinglePrimitive);
        w.Write(3);
        w.Write(pngBytes.Length);
        w.Write((byte)2); // Byte
        w.Write(pngBytes);

        w.Write(RecordMessageEnd);
        w.Flush();
        return ms.ToArray();
    }

    public static Image DeserializeImage(byte[] data)
    {
        if (data == null || data.Length == 0) return null;

        // Fast path: raw PNG/JPEG/GIF/BMP/WebP/ICO bytes (e.g. if not NRBF wrapped)
        if (LooksLikeRawImage(data))
        {
            return Image.FromBytes(data);
        }

        // Parse NRBF payload to extract byte[] "Data"
        try
        {
            var parsed = ParseNrbf(data);
            if (parsed.ByteArrays.Count > 0)
            {
                // Pick the largest byte array (the Data payload)
                byte[] best = null;
                foreach (byte[] arr in parsed.ByteArrays.Values)
                {
                    if (best == null || arr.Length > best.Length)
                    {
                        best = arr;
                    }
                }

                if (best != null && best.Length > 0)
                {
                    return Image.FromBytes(best);
                }
            }
        }
        catch { }

        // Fallback: scan for embedded PNG / JPEG / BMP / GIF signature inside NRBF wrapper
        byte[] extracted = TryExtractEmbeddedImage(data);
        if (extracted != null)
        {
            return Image.FromBytes(extracted);
        }

        return null;
    }

    private static bool LooksLikeRawImage(byte[] d)
    {
        if (d.Length < 4) return false;
        // PNG
        if (d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return true;
        // JPEG
        if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return true;
        // GIF
        if (d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x38) return true;
        // BMP
        if (d[0] == 0x42 && d[1] == 0x4D) return true;
        // WEBP
        if (d.Length >= 12 && d[0] == 0x52 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x46 && d[8] == 0x57 && d[9] == 0x45 && d[10] == 0x42 && d[11] == 0x50) return true;
        return false;
    }

    private static byte[] TryExtractEmbeddedImage(byte[] data)
    {
        for (int i = 0; i < data.Length - 8; i++)
        {
            // PNG signature
            if (data[i] == 0x89 && data[i + 1] == 0x50 && data[i + 2] == 0x4E && data[i + 3] == 0x47 &&
                data[i + 4] == 0x0D && data[i + 5] == 0x0A && data[i + 6] == 0x1A && data[i + 7] == 0x0A)
            {
                int len = data.Length - i;
                // Trim trailing MessageEnd (0x0B) if present
                if (data[^1] == RecordMessageEnd) len--;
                byte[] slice = new byte[len];
                Buffer.BlockCopy(data, i, slice, 0, len);
                return slice;
            }
        }

        return null;
    }

    private sealed class NrbfParseResult
    {
        public string RootClassName { get; set; }
        public Dictionary<string, object> RootFields { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> Strings { get; } = [];
        public Dictionary<int, byte[]> ByteArrays { get; } = [];
        public Dictionary<int, Dictionary<string, object>> Objects { get; } = [];

        public string GetString(string field)
        {
            if (!RootFields.TryGetValue(field, out object val)) return null;
            if (val is string s) return s;
            if (val is MemberRef r && Strings.TryGetValue(r.Id, out string rs)) return rs;
            return null;
        }

        public float GetFloat(string field, float fallback)
        {
            if (!RootFields.TryGetValue(field, out object val)) return fallback;
            return val switch
            {
                float f => f,
                double d => (float)d,
                int i => i,
                _ => fallback
            };
        }

        public int GetInt(string field, int fallback)
        {
            if (!RootFields.TryGetValue(field, out object val)) return fallback;
            if (val is int i) return i;
            if (val is Dictionary<string, object> nested && nested.TryGetValue("value__", out object iv) && iv is int ni) return ni;
            if (val is MemberRef r && Objects.TryGetValue(r.Id, out var obj) && obj.TryGetValue("value__", out object ov) && ov is int oi) return oi;
            return fallback;
        }
    }

    private readonly record struct MemberRef(int Id);

    private sealed class ClassSchema
    {
        public string Name { get; set; }
        public string[] MemberNames { get; set; }
        public byte[] BinaryTypes { get; set; }
        public object[] AdditionalInfos { get; set; }
    }

    private static NrbfParseResult ParseNrbf(byte[] data)
    {
        var result = new NrbfParseResult();
        var schemas = new Dictionary<int, ClassSchema>();

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms, Encoding.UTF8);

        int rootId = -1;

        while (ms.Position < ms.Length)
        {
            byte recType = r.ReadByte();
            if (recType == RecordMessageEnd) break;

            switch (recType)
            {
                case RecordSerializedStreamHeader:
                    rootId = r.ReadInt32();
                    r.ReadInt32(); // headerId
                    r.ReadInt32(); // major
                    r.ReadInt32(); // minor
                    break;

                case RecordBinaryLibrary:
                    r.ReadInt32(); // libraryId
                    ReadLengthPrefixedString(r);
                    break;

                case RecordClassWithMembersAndTypes:
                case RecordSystemClassWithMembersAndTypes:
                {
                    bool hasLibrary = recType == RecordClassWithMembersAndTypes;
                    var (objId, className, fields) = ReadClassRecord(r, hasLibrary, schemas, result);
                    result.Objects[objId] = fields;
                    if (objId == rootId || result.RootClassName == null)
                    {
                        result.RootClassName = className;
                        foreach (var kv in fields) result.RootFields[kv.Key] = kv.Value;
                    }
                    break;
                }

                case RecordBinaryObjectString:
                {
                    int objId = r.ReadInt32();
                    string str = ReadLengthPrefixedString(r);
                    result.Strings[objId] = str;
                    break;
                }

                case RecordArraySinglePrimitive:
                {
                    int objId = r.ReadInt32();
                    int len = r.ReadInt32();
                    byte primType = r.ReadByte();
                    if (primType == 2) // Byte
                    {
                        result.ByteArrays[objId] = r.ReadBytes(len);
                    }
                    else
                    {
                        SkipPrimitiveArray(r, primType, len);
                    }
                    break;
                }

                case RecordObjectNull:
                    break;

                default:
                    // Stop cleanly on unsupported trailing records once we've read root
                    return result;
            }
        }

        return result;
    }

    private static (int ObjectId, string Name, Dictionary<string, object> Fields) ReadClassRecord(
        BinaryReader r, bool hasLibrary, Dictionary<int, ClassSchema> schemas, NrbfParseResult result)
    {
        int objId = r.ReadInt32();
        string name = ReadLengthPrefixedString(r);
        int memberCount = r.ReadInt32();
        string[] memberNames = new string[memberCount];
        for (int i = 0; i < memberCount; i++) memberNames[i] = ReadLengthPrefixedString(r);

        byte[] binaryTypes = r.ReadBytes(memberCount);
        object[] additional = new object[memberCount];

        for (int i = 0; i < memberCount; i++)
        {
            additional[i] = binaryTypes[i] switch
            {
                0 or 7 => r.ReadByte(), // Primitive or PrimitiveArray -> PrimitiveTypeEnum
                3 => ReadLengthPrefixedString(r), // SystemClass
                4 => (ReadLengthPrefixedString(r), r.ReadInt32()), // Class (name, libId)
                _ => null
            };
        }

        if (hasLibrary) r.ReadInt32(); // libraryId

        var schema = new ClassSchema
        {
            Name = name,
            MemberNames = memberNames,
            BinaryTypes = binaryTypes,
            AdditionalInfos = additional
        };
        schemas[objId] = schema;

        var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < memberCount; i++)
        {
            fields[memberNames[i]] = ReadMemberValue(r, binaryTypes[i], additional[i], schemas, result);
        }

        return (objId, name, fields);
    }

    private static object ReadMemberValue(BinaryReader r, byte binaryType, object additional, Dictionary<int, ClassSchema> schemas, NrbfParseResult result)
    {
        if (binaryType == 0)
        {
            return ReadPrimitive(r, (byte)additional);
        }

        byte rec = r.ReadByte();
        switch (rec)
        {
            case RecordBinaryObjectString:
            {
                int id = r.ReadInt32();
                string s = ReadLengthPrefixedString(r);
                result.Strings[id] = s;
                return s;
            }
            case RecordMemberReference:
                return new MemberRef(r.ReadInt32());
            case RecordObjectNull:
                return null;
            case RecordClassWithMembersAndTypes:
            case RecordSystemClassWithMembersAndTypes:
            {
                var (id, _, fields) = ReadClassRecord(r, rec == RecordClassWithMembersAndTypes, schemas, result);
                result.Objects[id] = fields;
                return fields;
            }
            case RecordClassWithId:
            {
                int objId = r.ReadInt32();
                int metaId = r.ReadInt32();
                var schema = schemas[metaId];
                var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < schema.MemberNames.Length; i++)
                {
                    fields[schema.MemberNames[i]] = ReadMemberValue(r, schema.BinaryTypes[i], schema.AdditionalInfos[i], schemas, result);
                }
                result.Objects[objId] = fields;
                return fields;
            }
            case RecordArraySinglePrimitive:
            {
                int id = r.ReadInt32();
                int len = r.ReadInt32();
                byte primType = r.ReadByte();
                if (primType == 2)
                {
                    byte[] arr = r.ReadBytes(len);
                    result.ByteArrays[id] = arr;
                    return arr;
                }
                SkipPrimitiveArray(r, primType, len);
                return null;
            }
            default:
                return null;
        }
    }

    private static object ReadPrimitive(BinaryReader r, byte primType) => primType switch
    {
        1 => r.ReadBoolean(),
        2 => r.ReadByte(),
        3 => r.ReadChar(),
        5 => decimal.Parse(ReadLengthPrefixedString(r)),
        6 => r.ReadDouble(),
        7 => r.ReadInt16(),
        8 => r.ReadInt32(),
        9 => r.ReadInt64(),
        10 => r.ReadSByte(),
        11 => r.ReadSingle(),
        12 => new TimeSpan(r.ReadInt64()),
        13 => DateTime.FromBinary(r.ReadInt64()),
        14 => r.ReadUInt16(),
        15 => r.ReadUInt32(),
        16 => r.ReadUInt64(),
        18 => ReadLengthPrefixedString(r),
        _ => null
    };

    private static void SkipPrimitiveArray(BinaryReader r, byte primType, int len)
    {
        int elemSize = primType switch
        {
            1 or 2 or 10 => 1,
            7 or 14 => 2,
            8 or 11 or 15 => 4,
            6 or 9 or 12 or 13 or 16 => 8,
            _ => 1
        };
        r.BaseStream.Seek((long)elemSize * len, SeekOrigin.Current);
    }

    private static string ReadLengthPrefixedString(BinaryReader r)
    {
        int len = Read7BitEncodedInt(r);
        byte[] bytes = r.ReadBytes(len);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteLengthPrefixedString(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        Write7BitEncodedInt(w, bytes.Length);
        w.Write(bytes);
    }

    private static int Read7BitEncodedInt(BinaryReader r)
    {
        int count = 0;
        int shift = 0;
        byte b;
        do
        {
            b = r.ReadByte();
            count |= (b & 0x7F) << shift;
            shift += 7;
        } while ((b & 0x80) != 0);
        return count;
    }

    private static void Write7BitEncodedInt(BinaryWriter w, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80)
        {
            w.Write((byte)(v | 0x80));
            v >>= 7;
        }
        w.Write((byte)v);
    }
}
