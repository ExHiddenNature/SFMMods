using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SFM.Multiplayer.Networking.Serialization;

public static class SerializationExtensions
{
    public static void WriteVector3(this BinaryWriter writer, Vector3 v)
    {
        writer.Write(v.x);
        writer.Write(v.y);
        writer.Write(v.z);
    }

    public static Vector3 ReadVector3(this BinaryReader reader)
    {
        return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }

    public static void WriteQuaternion(this BinaryWriter writer, Quaternion q)
    {
        writer.Write(q.x);
        writer.Write(q.y);
        writer.Write(q.z);
        writer.Write(q.w);
    }

    public static Quaternion ReadQuaternion(this BinaryReader reader)
    {
        return new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }

    public static void WriteIntList(this BinaryWriter writer, IReadOnlyList<int>? list)
    {
        if (list == null || list.Count == 0)
        {
            writer.Write((ushort)0);
            return;
        }

        writer.Write((ushort)list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            writer.Write(list[i]);
        }
    }

    public static List<int> ReadIntList(this BinaryReader reader)
    {
        ushort count = reader.ReadUInt16();
        var list = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(reader.ReadInt32());
        }
        return list;
    }
}
