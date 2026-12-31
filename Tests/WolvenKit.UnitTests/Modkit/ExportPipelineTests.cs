using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using WolvenKit.Common;
using WolvenKit.Common.Model.Arguments;
using WolvenKit.Common.Services;
using WolvenKit.Core.Compression;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.Modkit.RED4;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.Modkit.RED4.RigFile;
using WolvenKit.Modkit.RED4.Tools;
using WolvenKit.RED4.Archive;
using WolvenKit.RED4.CR2W;

namespace WolvenKit.UnitTests.Modkit
{
    [TestClass]
    public class ExportPipelineTests
    {
        [ClassInitialize]
        public static void SetupClass(TestContext _)
        {
            if (!Oodle.Load())
            {
                Assert.Fail($"Could not load {Core.Constants.Oodle}.");
            }
        }

        private static ModTools CreateModTools()
        {
            var logger = new Mock<ILoggerService>().Object;
            var progress = new Mock<IProgressService<double>>().Object;
            var hashService = new Mock<IHashService>().Object;
            var hookService = new Mock<IHookService>().Object;
            var parser = new Red4ParserService(hashService, logger, hookService);
            var archiveManager = new Mock<IArchiveManager>().Object;
            return new ModTools(logger, progress, hashService, parser, archiveManager, hookService);
        }

        [TestMethod]
        public void Oodle_DecompressAndCopySegment_MatchesExpectedBytes()
        {
            var karkBytes = File.ReadAllBytes(Path.GetFullPath(Path.Combine("Resources", "1_oodle.kark")));
            var expected = File.ReadAllBytes(Path.GetFullPath(Path.Combine("Resources", "oodle.txt")));

            using var input = new MemoryStream(karkBytes);
            using var output = new MemoryStream();

            input.DecompressAndCopySegment(output, (uint)karkBytes.Length, (uint)expected.Length);

            CollectionAssert.AreEqual(expected, output.ToArray());
        }

        [TestMethod]
        public async Task Oodle_DecompressAndCopySegmentAsync_MatchesExpectedBytes()
        {
            var karkBytes = File.ReadAllBytes(Path.GetFullPath(Path.Combine("Resources", "1_oodle.kark")));
            var expected = File.ReadAllBytes(Path.GetFullPath(Path.Combine("Resources", "oodle.txt")));

            using var input = new MemoryStream(karkBytes);
            using var output = new MemoryStream();

            await input.DecompressAndCopySegmentAsync(output, (uint)karkBytes.Length, (uint)expected.Length);

            CollectionAssert.AreEqual(expected, output.ToArray());
        }

        [TestMethod]
        public void Oodle_DecompressAndCopySegment_TruncatedStreamThrowsEndOfStream()
        {
            var karkBytes = File.ReadAllBytes(Path.GetFullPath(Path.Combine("Resources", "1_oodle.kark")));
            var expectedLength = BitConverter.ToUInt32(karkBytes, 4);
            var truncated = karkBytes[..(karkBytes.Length / 2)];

            using var input = new MemoryStream(truncated);
            using var output = new MemoryStream();

            Assert.Throws<EndOfStreamException>(() =>
                input.DecompressAndCopySegment(output, (uint)karkBytes.Length, expectedLength));
        }

        [TestMethod]
        public void Archive_CanUncook_MatchesCookedExtensionsAndBuffers()
        {
            using var archive = new Archive("dummy.archive");
            archive.Files[1] = new FileEntry { NameHash64 = 1, GuessedExtension = ".mesh", SegmentsStart = 0, SegmentsEnd = 1 };
            archive.Files[2] = new FileEntry { NameHash64 = 2, GuessedExtension = ".xbm", SegmentsStart = 0, SegmentsEnd = 1 };
            archive.Files[3] = new FileEntry { NameHash64 = 3, GuessedExtension = ".bin", SegmentsStart = 0, SegmentsEnd = 1 };
            archive.Files[4] = new FileEntry { NameHash64 = 4, GuessedExtension = ".bin", SegmentsStart = 0, SegmentsEnd = 2 };

            Assert.IsTrue(archive.CanUncook(1));
            Assert.IsTrue(archive.CanUncook(2));
            Assert.IsFalse(archive.CanUncook(3));
            Assert.IsTrue(archive.CanUncook(4));
            Assert.IsFalse(archive.CanUncook(999));

            archive.ReleaseFileHandle();
            archive.ReleaseFileHandle();
        }

        [TestMethod]
        public void ModTools_IsAlreadyUncooked_IsReadOnly_AndClearResets()
        {
            var modTools = CreateModTools();
            var depot = @"C:\depot";
            var dest = @"C:\depot\base\test.xbm";
            var rel = @"base\test.xbm";

            Assert.IsFalse(modTools.IsAlreadyUncooked(depot, dest, rel));
            Assert.IsFalse(modTools.IsUncooked(depot, dest, rel));
            Assert.IsTrue(modTools.IsAlreadyUncooked(depot, dest, rel));
            Assert.IsTrue(modTools.IsUncooked(depot, dest, rel));

            modTools.ClearFileLookup();

            Assert.IsFalse(modTools.IsAlreadyUncooked(depot, dest, rel));
            Assert.IsFalse(modTools.IsUncooked(depot, dest, rel));
        }

        [TestMethod]
        public void MeshTools_UpdateMeshJoints_RemapsIndicesAndClampsOverflow()
        {
            var incoming = new RawArmature
            {
                BoneCount = 3,
                Names = ["root", "pelvis", "hand_r"]
            };
            var existing = new RawArmature
            {
                BoneCount = 4,
                Names = ["spine", "hand_r", "root", "pelvis"]
            };

            var container = new RawMeshContainer
            {
                positions = [Vector3.Zero, Vector3.One],
                weightCount = 2,
                boneindices = new ushort[,]
                {
                    { 0, 2 },
                    { 1, 99 } // out of range -> clamped to 0 ("root") -> mapped to 2
                }
            };
            var list = new List<RawMeshContainer> { container };

            MeshTools.UpdateMeshJoints(ref list, existing, incoming);

            Assert.AreEqual((ushort)2, container.boneindices[0, 0]);
            Assert.AreEqual((ushort)1, container.boneindices[0, 1]);
            Assert.AreEqual((ushort)3, container.boneindices[1, 0]);
            Assert.AreEqual((ushort)2, container.boneindices[1, 1]);
        }

        [TestMethod]
        public void MeshTools_UpdateMeshJoints_ThrowsOnMissingBone()
        {
            var incoming = new RawArmature { BoneCount = 2, Names = ["root", "missing_bone"] };
            var existing = new RawArmature { BoneCount = 1, Names = ["root"] };
            var list = new List<RawMeshContainer>
            {
                new()
                {
                    positions = [Vector3.Zero],
                    weightCount = 2,
                    boneindices = new ushort[,] { { 0, 1 } }
                }
            };

            var ex = Assert.Throws<WolvenKitException>(() => MeshTools.UpdateMeshJoints(ref list, existing, incoming));
            StringAssert.Contains(ex.Message, "missing_bone");
        }

        [TestMethod]
        public void MeshTools_ContainRawMesh_SpanReaderMatchesExpectedGeometry()
        {
            // 3 vertices, stride 16: pos(6) + pad(2) + boneIndices(4) + weights(4)
            // followed by 3 uint16 indices at offset 48.
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);

            var verts = new (short x, short y, short z, byte b0, byte w0, byte w1)[]
            {
                (32767, 0, 0, 1, 255, 0),
                (0, 32767, 0, 2, 127, 128),
                (0, 0, 32767, 0, 0, 0) // zero weight sum -> falls back to bone 0 weight 1
            };

            foreach (var v in verts)
            {
                bw.Write(v.x);
                bw.Write(v.y);
                bw.Write(v.z);
                bw.Write((ushort)0); // pad
                bw.Write(v.b0);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write(v.w0);
                bw.Write(v.w1);
                bw.Write((byte)0);
                bw.Write((byte)0);
            }

            // indices (triangle 0, 1, 2)
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)2);
            bw.Flush();

            var info = new MeshesInfo(1)
            {
                quantScale = new Vector4(1, 1, 1, 1),
                quantTrans = Vector4.Zero,
                appearances = new Dictionary<string, string[]> { ["default0"] = ["mat0"] }
            };
            info.vertCounts[0] = 3;
            info.indCounts[0] = 3;
            info.posnOffsets[0] = 0;
            info.indicesOffsets[0] = 48;
            info.vpStrides[0] = 16;
            info.weightCounts[0] = 4;
            info.LODLvl[0] = 1;

            var meshes = MeshTools.ContainRawMesh(ms, info, lodFilter: true);

            Assert.AreEqual(1, meshes.Count);
            var m = meshes[0];
            Assert.AreEqual(3, m.positions!.Length);
            // Z-up LH -> Y-up RH: (x, z, -y)
            Assert.AreEqual(1f, m.positions[0].X, 1e-4f);
            Assert.AreEqual(0f, m.positions[0].Y, 1e-4f);
            Assert.AreEqual(0f, m.positions[0].Z, 1e-4f);

            Assert.AreEqual(0f, m.positions[1].X, 1e-4f);
            Assert.AreEqual(0f, m.positions[1].Y, 1e-4f);
            Assert.AreEqual(-1f, m.positions[1].Z, 1e-4f);

            Assert.AreEqual(0f, m.positions[2].X, 1e-4f);
            Assert.AreEqual(1f, m.positions[2].Y, 1e-4f);
            Assert.AreEqual(0f, m.positions[2].Z, 1e-4f);

            Assert.AreEqual(1f, m.weights![0, 0], 1e-4f);
            Assert.AreEqual(1f, m.weights[1, 0] + m.weights[1, 1], 1e-4f);
            Assert.AreEqual(1f, m.weights[2, 0], 1e-4f);
            Assert.AreEqual((ushort)0, m.boneindices![2, 0]);
            CollectionAssert.AreEqual(new uint[] { 0, 1, 2 }, m.indices);
            Assert.AreEqual("mat0", m.materialNames![0]);
        }
    }
}
