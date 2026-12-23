using System;
using System.IO;
using System.Text;

namespace WolvenKit.App.Helpers;

/// <summary>
/// A simple photo studio as an HDR cube map, generated in code (no image files): dark floor and walls, a large
/// soft box overhead and two strip lights at the sides. Metal and glossy surfaces of the preview reflect it, as they
/// reflect the environment in the game's inventory icons. Written as a DDS cube map (RGBA16F) with a mip chain;
/// the smaller mips stand in for the blur of rough surfaces.
/// </summary>
public static class StudioEnvironment
{
    private const int FaceSize = 128;

    private static byte[]? s_dds;

    /// <summary>The cube map as DDS file bytes; generated once.</summary>
    public static byte[] GetDds() => s_dds ??= BuildDds();

    // Radiance seen in direction (x, y, z), y up.
    private static (float R, float G, float B) Radiance(float x, float y, float z)
    {
        // dark room: floor darker than the walls, a little brighter towards the ceiling
        var level = y < 0 ? 0.015f : 0.03f + 0.07f * y;

        // large soft box overhead
        if (y > 0.82f)
        {
            level += 3.0f * Smooth(0.82f, 0.9f, y);
        }

        // two upright strip lights left and right of the front, from slightly below eye level to well above
        var azimuth = MathF.Atan2(x, z);
        foreach (var center in new[] { -1.05f, 1.05f })
        {
            var da = MathF.Abs(azimuth - center);
            if (da < 0.16f && y > -0.1f && y < 0.75f)
            {
                level += 2.0f * Smooth(0.16f, 0.10f, da);
            }
        }

        // faint wide bounce from the front
        level += 0.08f * MathF.Max(0f, z) * MathF.Max(0f, 1f - MathF.Abs(y) * 2f);

        return (level, level, level * 1.02f);
    }

    private static float Smooth(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // Direct3D cube face order +X, -X, +Y, -Y, +Z, -Z; u to the right, v down, both -1..1.
    private static (float X, float Y, float Z) Direction(int face, float u, float v) => face switch
    {
        0 => (1f, -v, -u),
        1 => (-1f, -v, u),
        2 => (u, 1f, v),
        3 => (u, -1f, -v),
        4 => (u, -v, 1f),
        _ => (-u, -v, -1f),
    };

    private static byte[] BuildDds()
    {
        var mipCount = 1;
        for (var s = FaceSize; s > 1; s /= 2)
        {
            mipCount++;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        // DDS header with the legacy D3DFMT_A16B16G16R16F code (113), read by the DirectXTK loader
        writer.Write(0x20534444u); // "DDS "
        writer.Write(124u);
        writer.Write(0x1u | 0x2u | 0x4u | 0x8u | 0x1000u | 0x20000u); // caps, height, width, pitch, pixel format, mip count
        writer.Write((uint)FaceSize);
        writer.Write((uint)FaceSize);
        writer.Write((uint)(FaceSize * 8));
        writer.Write(0u); // depth
        writer.Write((uint)mipCount);
        for (var i = 0; i < 11; i++)
        {
            writer.Write(0u);
        }
        writer.Write(32u); // pixel format size
        writer.Write(0x4u); // four CC
        writer.Write(113u);
        for (var i = 0; i < 5; i++)
        {
            writer.Write(0u);
        }
        writer.Write(0x8u | 0x1000u | 0x400000u); // complex, texture, mip map
        writer.Write(0x200u | 0xFC00u); // cube map with all six faces
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);

        for (var face = 0; face < 6; face++)
        {
            var level = RenderFace(face);
            var size = FaceSize;
            while (true)
            {
                foreach (var value in level)
                {
                    writer.Write((Half)value);
                }
                if (size == 1)
                {
                    break;
                }
                level = Downsample(level, size);
                size /= 2;
            }
        }

        writer.Flush();
        return stream.ToArray();
    }

    // RGBA, row by row
    private static float[] RenderFace(int face)
    {
        var data = new float[FaceSize * FaceSize * 4];
        for (var py = 0; py < FaceSize; py++)
        {
            for (var px = 0; px < FaceSize; px++)
            {
                var u = (px + 0.5f) / FaceSize * 2f - 1f;
                var v = (py + 0.5f) / FaceSize * 2f - 1f;
                var (x, y, z) = Direction(face, u, v);
                var length = MathF.Sqrt(x * x + y * y + z * z);
                var (r, g, b) = Radiance(x / length, y / length, z / length);
                var i = (py * FaceSize + px) * 4;
                data[i] = r;
                data[i + 1] = g;
                data[i + 2] = b;
                data[i + 3] = 1f;
            }
        }
        return data;
    }

    private static float[] Downsample(float[] source, int size)
    {
        var half = size / 2;
        var result = new float[half * half * 4];
        for (var y = 0; y < half; y++)
        {
            for (var x = 0; x < half; x++)
            {
                for (var c = 0; c < 4; c++)
                {
                    result[(y * half + x) * 4 + c] = 0.25f * (
                        source[((2 * y) * size + 2 * x) * 4 + c] +
                        source[((2 * y) * size + 2 * x + 1) * 4 + c] +
                        source[((2 * y + 1) * size + 2 * x) * 4 + c] +
                        source[((2 * y + 1) * size + 2 * x + 1) * 4 + c]);
                }
            }
        }
        return result;
    }
}
