using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class SingleExportPackageFixture
{
    public static UnrealPackage Write(string path, ushort version, string className, byte[] payload,
        params string[] extraNames)
    {
        string[] names = ["None", "Core", "Class", className, "Fixture", .. extraNames];
        const int nameOffset = 56;
        int importOffset = nameOffset + names.Sum(n => 1 + (n.Length + 1) * 2 + 8);
        int exportOffset = importOffset + 32, payloadOffset = exportOffset + 32;
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(UnrealPackage.Magic);
            file.Write(version);
            file.Write((ushort)56);
            file.Write(0u);
            file.Write(names.Length);
            file.Write(nameOffset);
            file.Write(1);
            file.Write(exportOffset);
            file.Write(1);
            file.Write(importOffset);
            file.Write(new byte[16]); // GUID
            file.Write(0); // generation count
            foreach (string name in names)
            {
                if (name.Length + 1 >= 64) throw new ArgumentOutOfRangeException(nameof(extraNames));
                file.Write((byte)(name.Length + 1));
                file.Write(Encoding.Unicode.GetBytes(name + '\0'));
                file.Write(0UL);
            }

            file.BaseStream.Position = importOffset;
            WriteName(file, 1);
            WriteName(file, 2);
            file.Write(0); // outer
            WriteName(file, 3);

            file.BaseStream.Position = exportOffset;
            file.Write((byte)0x81); // class import -1
            file.Write((byte)0); // super
            file.Write(0); // outer
            file.Write(0);
            WriteName(file, 4);
            file.Write(0UL); // flags
            WriteTwoByteCompactIndex(file, payload.Length);
            WriteTwoByteCompactIndex(file, payloadOffset);
            file.Write(0);

            file.BaseStream.Position = payloadOffset;
            file.Write(payload);
        }
        return new UnrealPackage(path);
    }

    public static void WriteName(BinaryWriter writer, byte index)
    {
        writer.Write(index);
        writer.Write(0); // instance
    }

    private static void WriteTwoByteCompactIndex(BinaryWriter writer, int value)
    {
        if ((uint)value >= 8192) throw new ArgumentOutOfRangeException(nameof(value));
        writer.Write((byte)(0x40 | (value & 0x3F)));
        writer.Write((byte)(value >> 6));
    }
}
