using System;
using System.Collections.Generic;
using System.Linq;
using WolvenKit.RED4.Types;

namespace WolvenKit.Modkit.RED4.Animation
{
    // A clip's additionalTracks / additionalTransforms (animAnimation), carried through glTF in the clip extras
    // (schema 6) so they survive editing in Blender. Same plain shape as the track keys.

    internal readonly record struct AnimCurveKeySerializable(
        float Time,
        float Value
    );

    internal readonly record struct AnimAdditionalTrackSerializable(
        string Name,
        string TrackName,
        float ReferenceValue,
        string InterpolationType,
        string LinkType,
        List<AnimCurveKeySerializable> Values
    );

    internal readonly record struct AnimAdditionalTracksSerializable(
        bool OverwriteExistingValues,
        List<AnimAdditionalTrackSerializable> Entries
    );

    /// <summary>Translation and scale as x, y, z, w; rotation as i, j, k, r.</summary>
    internal readonly record struct AnimTransformSerializable(
        float[] Translation,
        float[] Rotation,
        float[] Scale
    );

    internal readonly record struct AnimAdditionalTransformSerializable(
        string Name,
        string ParentName,
        AnimTransformSerializable ReferenceTransformLs,
        AnimTransformSerializable Value
    );

    internal static class AdditionalData
    {
        public static AnimAdditionalTracksSerializable ToSerializable(animAdditionalFloatTrackContainer? container) =>
            new(
                container?.OverwriteExistingValues ?? false,
                // an entry's curve (and track info) is null when the file has none: facial animations' entries
                container?.Entries
                    .Where(entry => entry is not null)
                    .Select(entry => new AnimAdditionalTrackSerializable(
                        entry.Name.GetResolvedText() ?? "",
                        entry.TrackInfo is { } info ? info.Name.GetResolvedText() ?? "" : "",
                        entry.TrackInfo is { } reference ? (float)reference.ReferenceValue : 0f,
                        (entry.Values?.InterpolationType ?? Enums.EInterpolationType.Linear).ToString(),
                        (entry.Values?.LinkType ?? Enums.ESegmentsLinkType.ESLT_Normal).ToString(),
                        entry.Values?.OfType<CurvePoint<CFloat>>()
                            .Select(point => new AnimCurveKeySerializable(point.Point, point.Value))
                            .ToList() ?? new List<AnimCurveKeySerializable>()
                    )).ToList() ?? new List<AnimAdditionalTrackSerializable>()
            );

        public static List<AnimAdditionalTransformSerializable> ToSerializable(animAdditionalTransformContainer? container) =>
            container?.Entries
                .Select(handle => handle.Chunk)
                .OfType<animAdditionalTransformEntry>()
                .Select(entry => new AnimAdditionalTransformSerializable(
                    entry.TransformInfo.Name.GetResolvedText() ?? "",
                    entry.TransformInfo.ParentName.GetResolvedText() ?? "",
                    ToSerializable(entry.TransformInfo.ReferenceTransformLs),
                    ToSerializable(entry.Value)
                ))
                .ToList() ?? new List<AnimAdditionalTransformSerializable>();

        public static animAdditionalFloatTrackContainer FromSerializable(AnimAdditionalTracksSerializable tracks)
        {
            var container = new animAdditionalFloatTrackContainer
            {
                OverwriteExistingValues = tracks.OverwriteExistingValues,
            };

            foreach (var track in tracks.Entries ?? new List<AnimAdditionalTrackSerializable>())
            {
                var values = new CLegacySingleChannelCurve<CFloat>
                {
                    InterpolationType = ParseEnum(track.InterpolationType, Enums.EInterpolationType.Linear),
                    LinkType = ParseEnum(track.LinkType, Enums.ESegmentsLinkType.ESLT_Normal),
                };
                foreach (var key in track.Values ?? new List<AnimCurveKeySerializable>())
                {
                    values.Add(key.Time, (CFloat)key.Value);
                }

                container.Entries.Add(new animAdditionalFloatTrackEntry
                {
                    Name = track.Name ?? "",
                    TrackInfo = new animFloatTrackInfo
                    {
                        Name = track.TrackName ?? "",
                        ReferenceValue = track.ReferenceValue,
                    },
                    Values = values,
                });
            }

            return container;
        }

        public static animAdditionalTransformContainer FromSerializable(List<AnimAdditionalTransformSerializable> transforms)
        {
            var container = new animAdditionalTransformContainer();

            foreach (var transform in transforms)
            {
                container.Entries.Add(new CHandle<animAdditionalTransformEntry>(new animAdditionalTransformEntry
                {
                    TransformInfo = new animTransformInfo
                    {
                        Name = transform.Name ?? "",
                        ParentName = transform.ParentName ?? "",
                        ReferenceTransformLs = FromSerializable(transform.ReferenceTransformLs),
                    },
                    Value = FromSerializable(transform.Value),
                }));
            }

            return container;
        }

        private static AnimTransformSerializable ToSerializable(QsTransform transform) =>
            new(
                new float[] { transform.Translation.X, transform.Translation.Y, transform.Translation.Z, transform.Translation.W },
                new float[] { transform.Rotation.I, transform.Rotation.J, transform.Rotation.K, transform.Rotation.R },
                new float[] { transform.Scale.X, transform.Scale.Y, transform.Scale.Z, transform.Scale.W }
            );

        private static QsTransform FromSerializable(AnimTransformSerializable transform)
        {
            var t = Pad(transform.Translation, 0f, 0f, 0f, 0f);
            var r = Pad(transform.Rotation, 0f, 0f, 0f, 1f);
            var s = Pad(transform.Scale, 1f, 1f, 1f, 1f);

            return new QsTransform
            {
                Translation = new Vector4 { X = t[0], Y = t[1], Z = t[2], W = t[3] },
                Rotation = new Quaternion { I = r[0], J = r[1], K = r[2], R = r[3] },
                Scale = new Vector4 { X = s[0], Y = s[1], Z = s[2], W = s[3] },
            };
        }

        // a missing or short array keeps the identity value for the rest
        private static float[] Pad(float[]? values, params float[] defaults)
        {
            var result = (float[])defaults.Clone();
            if (values is not null)
            {
                Array.Copy(values, result, Math.Min(values.Length, result.Length));
            }
            return result;
        }

        private static TEnum ParseEnum<TEnum>(string? value, TEnum fallback) where TEnum : struct, Enum =>
            Enum.TryParse<TEnum>(value, out var parsed) ? parsed : fallback;
    }
}
