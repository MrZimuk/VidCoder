using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using HandBrake.Interop.Interop;
using HandBrake.Interop.Interop.Json.Encode;
using HandBrake.Interop.Interop.Json.Scan;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;
using Shouldly;
using VidCoderCommon.Model;
using VidCoderCommon.Model.Job;
using VidCoderCommon.Services;
using VidCoderCommon.Utilities;

namespace VidCoderCommon.Tests.Utilities;

[TestClass]
[DoNotParallelize]
public class MatroskaCommentMetadataTests
{
	private const uint IdEbml = 0x1A45DFA3;
	private const uint IdDocType = 0x4282;
	private const uint IdSegment = 0x18538067;
	private const uint IdSeekHead = 0x114D9B74;
	private const uint IdSeek = 0x4DBB;
	private const uint IdSeekId = 0x53AB;
	private const uint IdSeekPosition = 0x53AC;
	private const uint IdTags = 0x1254C367;
	private const uint IdTag = 0x7373;
	private const uint IdTargets = 0x63C0;
	private const uint IdTargetTypeValue = 0x68CA;
	private const uint IdTagTrackUid = 0x63C5;
	private const uint IdTagEditionUid = 0x63C9;
	private const uint IdTagChapterUid = 0x63C4;
	private const uint IdTagAttachmentUid = 0x63C6;
	private const uint IdSimpleTag = 0x67C8;
	private const uint IdTagName = 0x45A3;
	private const uint IdTagString = 0x4487;
	private const uint IdCluster = 0x1F43B675;
	private const uint IdCues = 0x1C53BB6B;

	private const string SampleMultilineNote =
		"Line 1: MKV Gallery note\nLine 2: Привет мир 🚀 日本語\r\nLine 3: Quotes \"double\" 'single' & <tag> 100%";

	// Same minimal valid 5-frame 64x64 H.264 MP4 used to produce real HandBrake MKVs without external tools.
	private const string MinimalMp4Base64 =
		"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";

	private string tempDir;

	[ClassInitialize]
	public static void ClassInit(TestContext context)
	{
		string libDir = FindLibDirectory();
		if (libDir != null)
		{
			string currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
			if (!currentPath.Split(Path.PathSeparator).Any(p => p.Equals(libDir, StringComparison.OrdinalIgnoreCase)))
			{
				Environment.SetEnvironmentVariable("PATH", libDir + Path.PathSeparator + currentPath);
			}
		}
	}

	[TestInitialize]
	public void TestInit()
	{
		this.tempDir = Path.Combine(Path.GetTempPath(), "VidCoderMkvMetaTests_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(this.tempDir);
	}

	[TestCleanup]
	public void TestCleanup()
	{
		if (Directory.Exists(this.tempDir))
		{
			Directory.Delete(this.tempDir, recursive: true);
		}
	}

	[TestMethod]
	public void PreserveCommentMetadata_ReadsGlobalMkvCommentBeforeCluster_IntoMp4()
	{
		string srcMkv = Path.Combine(this.tempDir, "src.mkv");
		string outMp4 = Path.Combine(this.tempDir, "out.mp4");

		byte[] tags = MakeTagsElement(
			MakeTag(Array.Empty<byte>(), ("COMMENT", Encoding.UTF8.GetBytes(SampleMultilineNote))));
		byte[] mkvBytes = BuildSimpleMkv(Concat(tags, MakeClusterElement(new byte[32])));

		File.WriteAllBytes(srcMkv, mkvBytes);
		File.WriteAllBytes(outMp4, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcMkv, outMp4, "av_mp4", outMp4);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outMp4);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(Encoding.UTF8.GetBytes(SampleMultilineNote));
		Encoding.UTF8.GetString(result.CommentUtf8).ShouldBe(SampleMultilineNote);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_AcceptsTargetTypeValue50_AndIgnoresOtherTargetTypeValues()
	{
		string srcMkv = Path.Combine(this.tempDir, "targets.mkv");

		byte[] note50 = Encoding.UTF8.GetBytes("Global target 50\nLine 2");
		byte[] tags = MakeTagsElement(
			MakeTag(MakeTargetsElement(targetTypeValue: 70), ("COMMENT", Encoding.UTF8.GetBytes("Album level 70"))),
			MakeTag(MakeTargetsElement(targetTypeValue: 50), ("COMMENT", note50)),
			MakeTag(MakeTargetsElement(targetTypeValue: 30), ("COMMENT", Encoding.UTF8.GetBytes("Track level 30"))));

		File.WriteAllBytes(srcMkv, BuildSimpleMkv(Concat(tags, MakeClusterElement(new byte[16]))));

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcMkv);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(note50);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_IgnoresTrackChapterEditionAndAttachmentScopedTags()
	{
		string srcMkv = Path.Combine(this.tempDir, "scoped.mkv");

		byte[] globalNote = Encoding.UTF8.GetBytes("Container global note");
		byte[] tags = MakeTagsElement(
			MakeTag(MakeTargetsElement(trackUid: 1), ("COMMENT", Encoding.UTF8.GetBytes("Track scoped"))),
			MakeTag(MakeTargetsElement(editionUid: 2), ("COMMENT", Encoding.UTF8.GetBytes("Edition scoped"))),
			MakeTag(MakeTargetsElement(chapterUid: 3), ("COMMENT", Encoding.UTF8.GetBytes("Chapter scoped"))),
			MakeTag(MakeTargetsElement(attachmentUid: 4), ("COMMENT", Encoding.UTF8.GetBytes("Attachment scoped"))),
			MakeTag(MakeTargetsElement(targetTypeValue: 50, trackUid: 0), ("COMMENT", globalNote)));

		File.WriteAllBytes(srcMkv, BuildSimpleMkv(tags));

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcMkv);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(globalNote);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_AppliesPriorityCommentOverSummaryOverDescription()
	{
		string mkvAll = Path.Combine(this.tempDir, "all.mkv");
		string mkvSummaryDesc = Path.Combine(this.tempDir, "sum_desc.mkv");
		string mkvDescOnly = Path.Combine(this.tempDir, "desc_only.mkv");

		byte[] commentBytes = Encoding.UTF8.GetBytes("From COMMENT");
		byte[] summaryBytes = Encoding.UTF8.GetBytes("From SUMMARY");
		byte[] descBytes = Encoding.UTF8.GetBytes("From DESCRIPTION");

		File.WriteAllBytes(mkvAll, BuildSimpleMkv(MakeTagsElement(
			MakeTag(Array.Empty<byte>(), ("DESCRIPTION", descBytes), ("SUMMARY", summaryBytes), ("COMMENT", commentBytes)))));

		File.WriteAllBytes(mkvSummaryDesc, BuildSimpleMkv(MakeTagsElement(
			MakeTag(Array.Empty<byte>(), ("DESCRIPTION", descBytes), ("SUMMARY", summaryBytes)))));

		File.WriteAllBytes(mkvDescOnly, BuildSimpleMkv(MakeTagsElement(
			MakeTag(Array.Empty<byte>(), ("DESCRIPTION", descBytes)))));

		var allResult = IsobmffCommentMetadata.ReadSourceCommentMetadata(mkvAll);
		allResult.ShouldNotBeNull();
		allResult.CommentUtf8.ShouldBe(commentBytes);
		allResult.DescriptionUtf8.ShouldBe(descBytes);

		var sumResult = IsobmffCommentMetadata.ReadSourceCommentMetadata(mkvSummaryDesc);
		sumResult.ShouldNotBeNull();
		sumResult.CommentUtf8.ShouldBe(summaryBytes);
		sumResult.DescriptionUtf8.ShouldBe(descBytes);

		var descResult = IsobmffCommentMetadata.ReadSourceCommentMetadata(mkvDescOnly);
		descResult.ShouldNotBeNull();
		descResult.CommentUtf8.ShouldBeNull();
		descResult.DescriptionUtf8.ShouldBe(descBytes);

		string outMp4 = Path.Combine(this.tempDir, "desc_out.mp4");
		File.WriteAllBytes(outMp4, Convert.FromBase64String(MinimalMp4Base64));
		IsobmffCommentMetadata.PreserveCommentMetadata(mkvDescOnly, outMp4, "av_mp4", outMp4).ShouldBeTrue();

		var written = IsobmffCommentMetadata.ReadOutputCommentMetadata(outMp4);
		written.ShouldNotBeNull();
		written.CommentUtf8.ShouldBe(descBytes);
		written.DescriptionUtf8.ShouldBe(descBytes);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_FollowsChainedSeekHeadToEofTags_WithUnknownSizeSegmentAndCluster()
	{
		string srcMkv = Path.Combine(this.tempDir, "chained_seekhead.mkv");

		byte[] noteBytes = Encoding.UTF8.GetBytes("Chained SeekHead EOF note\nLine 2");
		byte[] ebmlHeader = MakeEbmlHeader("matroska");

		// Placeholder primary SeekHead -> Cluster (unknown size) -> Secondary SeekHead -> Tags
		// Measure exact SeekHead size first using dummy offsets of same byte width (4-byte uint32 positions).
		byte[] clusterHeader = MakeUnknownSizeElementHeader(IdCluster);
		byte[] clusterBody = new byte[64];
		byte[] tagsElem = MakeTagsElement(MakeTag(MakeTargetsElement(targetTypeValue: 50), ("COMMENT", noteBytes)));

		byte[] dummySeek2 = MakeSeekHeadElement((IdTags, 0x01000000UL));
		byte[] dummySeek1 = MakeSeekHeadElement((IdSeekHead, 0x01000000UL));

		ulong seek2Pos = (ulong)(dummySeek1.Length + clusterHeader.Length + clusterBody.Length);
		ulong tagsPos = seek2Pos + (ulong)dummySeek2.Length;

		byte[] seek1 = MakeSeekHeadElement((IdSeekHead, seek2Pos));
		byte[] seek2 = MakeSeekHeadElement((IdTags, tagsPos));
		seek1.Length.ShouldBe(dummySeek1.Length);
		seek2.Length.ShouldBe(dummySeek2.Length);

		byte[] segmentHeader = MakeUnknownSizeElementHeader(IdSegment);
		byte[] mkvBytes = Concat(ebmlHeader, segmentHeader, seek1, clusterHeader, clusterBody, seek2, tagsElem);
		File.WriteAllBytes(srcMkv, mkvBytes);

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcMkv);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_FindsAppendedEofTagsAfterCuesWithoutSeekTagsEntry_EvenWithUnknownSizeCluster()
	{
		string srcMkv = Path.Combine(this.tempDir, "appended_after_cues.mkv");

		byte[] staleBytes = Encoding.UTF8.GetBytes("Old comment");
		byte[] freshBytes = Encoding.UTF8.GetBytes("Updated Gallery note\nLine 2 🚀");

		byte[] ebmlHeader = MakeEbmlHeader("matroska");
		byte[] segmentHeader = MakeUnknownSizeElementHeader(IdSegment);

		// Earlier Tags block (indexed or pre-cluster) + unknown-size Cluster + Cues + unindexed appended Tags
		byte[] earlierTags = MakeTagsElement(
			MakeTag(Array.Empty<byte>(), ("ENCODER", Encoding.UTF8.GetBytes("Lavf")), ("COMMENT", staleBytes)));
		byte[] clusterHeader = MakeUnknownSizeElementHeader(IdCluster);
		byte[] clusterBody = new byte[48];
		byte[] cues = MakeElement(IdCues, new byte[24]);
		byte[] appendedTags = MakeTagsElement(
			MakeTag(MakeTargetsElement(targetTypeValue: 50), ("COMMENT", freshBytes)));

		byte[] dummySeekHead = MakeSeekHeadElement((IdCues, 0x01000000UL));
		ulong cuesPos = (ulong)(dummySeekHead.Length + earlierTags.Length + clusterHeader.Length + clusterBody.Length);
		byte[] seekHead = MakeSeekHeadElement((IdCues, cuesPos));
		seekHead.Length.ShouldBe(dummySeekHead.Length);

		byte[] mkvBytes = Concat(ebmlHeader, segmentHeader, seekHead, earlierTags, clusterHeader, clusterBody, cues, appendedTags);
		File.WriteAllBytes(srcMkv, mkvBytes);

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcMkv);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(freshBytes);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_FindsUnindexedTrailingTagsAfterKnownSizeCluster()
	{
		string srcMkv = Path.Combine(this.tempDir, "unindexed_trailing.mkv");
		byte[] noteBytes = Encoding.UTF8.GetBytes("Trailing unindexed note\nLine 2");

		byte[] cluster = MakeClusterElement(new byte[40]);
		byte[] tags = MakeTagsElement(MakeTag(Array.Empty<byte>(), ("COMMENT", noteBytes)));
		File.WriteAllBytes(srcMkv, BuildSimpleMkv(Concat(cluster, tags)));

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcMkv);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void ReadSourceCommentMetadata_TrimsTrailingNul_AndHandlesCorruptOrTruncatedEbmlSafely()
	{
		string srcNul = Path.Combine(this.tempDir, "nul_padded.mkv");
		byte[] expectedBytes = Encoding.UTF8.GetBytes("Line 1\nLine 2\r\nLine 3");
		byte[] paddedBytes = Concat(expectedBytes, new byte[] { 0x00, 0x00 });

		File.WriteAllBytes(srcNul, BuildSimpleMkv(MakeTagsElement(MakeTag(Array.Empty<byte>(), ("COMMENT", paddedBytes)))));

		var nulResult = IsobmffCommentMetadata.ReadSourceCommentMetadata(srcNul);
		nulResult.ShouldNotBeNull();
		nulResult.CommentUtf8.ShouldBe(expectedBytes);

		string srcCorrupt = Path.Combine(this.tempDir, "corrupt.mkv");
		File.WriteAllBytes(srcCorrupt, new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01, 0xFF, 0xFF });
		IsobmffCommentMetadata.ReadSourceCommentMetadata(srcCorrupt).ShouldBeNull();
	}

	[TestMethod]
	public void ReEncode_MkvWithAppendedEofCommentAfterCues_ToMp4StandardAndFaststart_PreservesMultilineUtf8()
	{
		string seedMp4 = Path.Combine(this.tempDir, "seed.mp4");
		string srcMkv = Path.Combine(this.tempDir, "source.mkv");
		File.WriteAllBytes(seedMp4, Convert.FromBase64String(MinimalMp4Base64));

		RunHandBrakeEncode(seedMp4, srcMkv, "av_mkv", optimize: false, passThroughMetadata: false);

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		byte[] appendedTags = MakeTagsElement(MakeTag(MakeTargetsElement(targetTypeValue: 50), ("COMMENT", noteBytes)));
		AppendTagsToHandBrakeMkvAfterCues(srcMkv, appendedTags);

		foreach (bool optimize in new[] { false, true })
		{
			string outMp4 = Path.Combine(this.tempDir, $"mkv_to_mp4_{(optimize ? "opt" : "std")}.mp4");
			RunHandBrakeEncode(srcMkv, outMp4, "av_mp4", optimize, passThroughMetadata: true);

			// HandBrake ignores MKV COMMENT tags natively.
			IsobmffCommentMetadata.ReadOutputCommentMetadata(outMp4)?.CommentUtf8.ShouldBeNull();

			bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcMkv, outMp4, "av_mp4", outMp4);
			updated.ShouldBeTrue();

			IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outMp4);
			result.ShouldNotBeNull();
			result.CommentUtf8.ShouldBe(noteBytes);
			Encoding.UTF8.GetString(result.CommentUtf8).ShouldBe(SampleMultilineNote);

			ScanFirstTitle(outMp4).ShouldNotBeNull();
		}
	}

	[TestMethod]
	public void ReEncode_MkvWithComment_ToMov_PreservesMultilineUtf8()
	{
		string seedMp4 = Path.Combine(this.tempDir, "seed.mp4");
		string srcMkv = Path.Combine(this.tempDir, "source.mkv");
		string outMov = Path.Combine(this.tempDir, "out.mov");
		File.WriteAllBytes(seedMp4, Convert.FromBase64String(MinimalMp4Base64));

		RunHandBrakeEncode(seedMp4, srcMkv, "av_mkv", optimize: false, passThroughMetadata: false);

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		AppendTagsToHandBrakeMkvAfterCues(srcMkv, MakeTagsElement(MakeTag(Array.Empty<byte>(), ("COMMENT", noteBytes))));

		RunHandBrakeEncode(srcMkv, outMov, "av_mov", optimize: true, passThroughMetadata: true);
		IsobmffCommentMetadata.ReadOutputCommentMetadata(outMov).ShouldBeNull();

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcMkv, outMov, "av_mov", outMov);
		updated.ShouldBeTrue();

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outMov);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);

		ScanFirstTitle(outMov).ShouldNotBeNull();
	}

	[TestMethod]
	public void ReEncode_MkvWithDescriptionOnly_ToMp4_PopulatesCommentAndDescription()
	{
		string seedMp4 = Path.Combine(this.tempDir, "seed.mp4");
		string srcMkv = Path.Combine(this.tempDir, "source_desc.mkv");
		string outMp4 = Path.Combine(this.tempDir, "out_desc.mp4");
		File.WriteAllBytes(seedMp4, Convert.FromBase64String(MinimalMp4Base64));

		RunHandBrakeEncode(seedMp4, srcMkv, "av_mkv", optimize: false, passThroughMetadata: false);

		byte[] descBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		AppendTagsToHandBrakeMkvAfterCues(srcMkv, MakeTagsElement(MakeTag(MakeTargetsElement(targetTypeValue: 50), ("DESCRIPTION", descBytes))));

		RunHandBrakeEncode(srcMkv, outMp4, "av_mp4", optimize: false, passThroughMetadata: true);
		IsobmffCommentMetadata.PreserveCommentMetadata(srcMkv, outMp4, "av_mp4", outMp4).ShouldBeTrue();

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outMp4);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(descBytes);
		result.DescriptionUtf8.ShouldBe(descBytes);
	}

	/// <summary>
	/// Appends a Tags element at EOF of a HandBrake-generated MKV (without adding Seek(Tags) to SeekHead)
	/// and updates the Segment element size to encompass the appended Tags element.
	/// </summary>
	private static void AppendTagsToHandBrakeMkvAfterCues(string mkvPath, byte[] tagsElement)
	{
		byte[] original = File.ReadAllBytes(mkvPath);
		int pos = 0;
		pos = SkipEbmlElement(original, pos, IdEbml);

		if (ReadElementId(original, ref pos) != IdSegment)
		{
			throw new InvalidOperationException("Segment element not found in MKV.");
		}

		int segSizePos = pos;
		int segSizeLen = GetVintLength(original[segSizePos]);
		ulong segSize = ReadDataSize(original, ref pos, out bool isUnknown);

		byte[] combined = Concat(original, tagsElement);
		if (!isUnknown)
		{
			ulong newSegSize = segSize + (ulong)tagsElement.Length;
			WriteVintSizeInPlace(combined, segSizePos, segSizeLen, newSegSize);
		}

		File.WriteAllBytes(mkvPath, combined);
	}

	private static int SkipEbmlElement(byte[] buf, int pos, uint expectedId)
	{
		uint id = ReadElementId(buf, ref pos);
		id.ShouldBe(expectedId);
		ulong size = ReadDataSize(buf, ref pos, out bool isUnknown);
		isUnknown.ShouldBeFalse();
		return pos + (int)size;
	}

	private static uint ReadElementId(byte[] buf, ref int pos)
	{
		int len = GetVintLength(buf[pos]);
		uint val = buf[pos];
		for (int i = 1; i < len; i++)
		{
			val = (val << 8) | buf[pos + i];
		}

		pos += len;
		return val;
	}

	private static ulong ReadDataSize(byte[] buf, ref int pos, out bool isUnknown)
	{
		int len = GetVintLength(buf[pos]);
		int mask = 1 << (8 - len);
		ulong val = (ulong)(buf[pos] & (mask - 1));
		for (int i = 1; i < len; i++)
		{
			val = (val << 8) | buf[pos + i];
		}

		pos += len;
		isUnknown = val == ((1UL << (7 * len)) - 1UL);
		return val;
	}

	private static void WriteVintSizeInPlace(byte[] buf, int offset, int vintLen, ulong size)
	{
		ulong encoded = size | (1UL << (7 * vintLen));
		for (int i = vintLen - 1; i >= 0; i--)
		{
			buf[offset + i] = (byte)(encoded & 0xFF);
			encoded >>= 8;
		}
	}

	private static int GetVintLength(byte first)
	{
		int mask = 0x80;
		for (int len = 1; len <= 8; len++)
		{
			if ((first & mask) != 0)
			{
				return len;
			}

			mask >>= 1;
		}

		throw new InvalidOperationException("Invalid VINT byte.");
	}

	private static byte[] BuildSimpleMkv(byte[] segmentBody)
	{
		return Concat(MakeEbmlHeader("matroska"), MakeElement(IdSegment, segmentBody));
	}

	private static byte[] MakeEbmlHeader(string docType)
	{
		return MakeElement(IdEbml, MakeElement(IdDocType, Encoding.ASCII.GetBytes(docType)));
	}

	private static byte[] MakeClusterElement(byte[] payload)
	{
		return MakeElement(IdCluster, payload);
	}

	private static byte[] MakeSeekHeadElement(params (uint SeekId, ulong SeekPos)[] entries)
	{
		var parts = new List<byte[]>();
		foreach ((uint id, ulong pos) in entries)
		{
			byte[] idBytes = EncodeIdBytes(id);
			byte[] posBytes = EncodeUInt64Minimal(pos, minBytes: 4);
			parts.Add(MakeElement(IdSeek, Concat(MakeElement(IdSeekId, idBytes), MakeElement(IdSeekPosition, posBytes))));
		}

		return MakeElement(IdSeekHead, Concat(parts.ToArray()));
	}

	private static byte[] MakeTagsElement(params byte[][] tags)
	{
		return MakeElement(IdTags, Concat(tags));
	}

	private static byte[] MakeTag(byte[] targetsPayload, params (string Name, byte[] Value)[] simpleTags)
	{
		var parts = new List<byte[]>
		{
			MakeElement(IdTargets, targetsPayload)
		};
		foreach ((string name, byte[] value) in simpleTags)
		{
			parts.Add(MakeElement(IdSimpleTag, Concat(
				MakeElement(IdTagName, Encoding.UTF8.GetBytes(name)),
				MakeElement(IdTagString, value))));
		}

		return MakeElement(IdTag, Concat(parts.ToArray()));
	}

	private static byte[] MakeTargetsElement(
		ulong? targetTypeValue = null,
		ulong? trackUid = null,
		ulong? editionUid = null,
		ulong? chapterUid = null,
		ulong? attachmentUid = null)
	{
		var parts = new List<byte[]>();
		if (targetTypeValue.HasValue)
		{
			parts.Add(MakeElement(IdTargetTypeValue, EncodeUInt64Minimal(targetTypeValue.Value, 1)));
		}

		if (trackUid.HasValue)
		{
			parts.Add(MakeElement(IdTagTrackUid, EncodeUInt64Minimal(trackUid.Value, 1)));
		}

		if (editionUid.HasValue)
		{
			parts.Add(MakeElement(IdTagEditionUid, EncodeUInt64Minimal(editionUid.Value, 1)));
		}

		if (chapterUid.HasValue)
		{
			parts.Add(MakeElement(IdTagChapterUid, EncodeUInt64Minimal(chapterUid.Value, 1)));
		}

		if (attachmentUid.HasValue)
		{
			parts.Add(MakeElement(IdTagAttachmentUid, EncodeUInt64Minimal(attachmentUid.Value, 1)));
		}

		return Concat(parts.ToArray());
	}

	private static byte[] MakeUnknownSizeElementHeader(uint id)
	{
		return Concat(EncodeIdBytes(id), new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
	}

	private static byte[] MakeElement(uint id, byte[] payload)
	{
		return Concat(EncodeIdBytes(id), EncodeVintSize((ulong)payload.Length), payload);
	}

	private static byte[] EncodeIdBytes(uint id)
	{
		if (id <= 0xFF)
		{
			return new[] { (byte)id };
		}

		if (id <= 0xFFFF)
		{
			return new[] { (byte)(id >> 8), (byte)id };
		}

		if (id <= 0xFFFFFF)
		{
			return new[] { (byte)(id >> 16), (byte)(id >> 8), (byte)id };
		}

		return new[] { (byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id };
	}

	private static byte[] EncodeVintSize(ulong size)
	{
		for (int len = 1; len <= 8; len++)
		{
			ulong maxVal = (1UL << (7 * len)) - 2UL;
			if (size <= maxVal)
			{
				byte[] bytes = new byte[len];
				ulong encoded = size | (1UL << (7 * len));
				for (int i = len - 1; i >= 0; i--)
				{
					bytes[i] = (byte)(encoded & 0xFF);
					encoded >>= 8;
				}

				return bytes;
			}
		}

		throw new ArgumentOutOfRangeException(nameof(size));
	}

	private static byte[] EncodeUInt64Minimal(ulong val, int minBytes)
	{
		var bytes = new List<byte>();
		ulong tmp = val;
		do
		{
			bytes.Add((byte)(tmp & 0xFF));
			tmp >>= 8;
		}
		while (tmp > 0);

		while (bytes.Count < minBytes)
		{
			bytes.Add(0);
		}

		bytes.Reverse();
		return bytes.ToArray();
	}

	private static byte[] Concat(params byte[][] arrays)
	{
		int total = arrays.Sum(a => a.Length);
		byte[] result = new byte[total];
		int offset = 0;
		foreach (byte[] arr in arrays)
		{
			Buffer.BlockCopy(arr, 0, result, offset, arr.Length);
			offset += arr.Length;
		}

		return result;
	}

	private static void RunHandBrakeEncode(string srcPath, string dstPath, string containerName, bool optimize, bool passThroughMetadata)
	{
		HandBrakeUtils.EnsureGlobalInit(false);
		using var instance = new HandBrakeInstance();
		instance.Initialize(1, noHardware: false);

		using var scanDone = new ManualResetEventSlim(false);
		using var encodeDone = new ManualResetEventSlim(false);
		int encodeError = -1;

		instance.ScanCompleted += (_, _) => scanDone.Set();
		instance.EncodeCompleted += (_, e) =>
		{
			encodeError = (int)e.Error;
			encodeDone.Set();
		};

		instance.StartScan(new List<string> { srcPath }, 1, TimeSpan.Zero, TimeSpan.Zero, 0, new List<string>(), 0, false);
		scanDone.Wait(TimeSpan.FromSeconds(30)).ShouldBeTrue("HandBrake scan timed out.");

		SourceTitle title = instance.Titles.TitleList[0];
		var profile = new VCProfile
		{
			ContainerName = containerName,
			Optimize = optimize,
			VideoEncoder = "x264",
			VideoEncodeRateType = VCVideoEncodeRateType.ConstantQuality,
			Quality = 28m,
			VideoPreset = "ultrafast",
			AudioEncodings = new List<AudioEncoding>(),
			AudioCopyMask = new List<CopyMaskChoice>(),
			AudioEncoderFallback = "av_aac",
			CroppingType = VCCroppingType.None,
			SizingMode = VCSizingMode.Automatic,
			ScalingMode = VCScalingMode.DownscaleOnly,
			UseAnamorphic = false
		};

		var job = new VCJob
		{
			SourceType = SourceType.File,
			SourcePath = srcPath,
			Title = title.Index,
			RangeType = VideoRangeType.Frames,
			FramesStart = 0,
			FramesEnd = 4,
			AudioTracks = new List<ChosenAudioTrack>(),
			Subtitles = new VCSubtitles
			{
				SourceSubtitles = new List<ChosenSourceSubtitle>(),
				FileSubtitles = new List<FileSubtitle>()
			},
			PassThroughMetadata = passThroughMetadata,
			FinalOutputPath = dstPath,
			EncodingProfile = profile
		};

		var factory = new JsonEncodeFactory(Substitute.For<ILogger>());
		JsonEncodeObject encodeObject = factory.CreateJsonObject(job, title, "Chapter {0}", new JobConfiguration(), -1, isEncode: true, hwDecode: 0);
		string json = JsonSerializer.Serialize(encodeObject, JsonOptions.Plain);

		instance.StartEncode(json);
		encodeDone.Wait(TimeSpan.FromSeconds(30)).ShouldBeTrue("HandBrake encode timed out.");
		encodeError.ShouldBe(0);
	}

	private static SourceTitle ScanFirstTitle(string filePath)
	{
		HandBrakeUtils.EnsureGlobalInit(false);
		using var instance = new HandBrakeInstance();
		instance.Initialize(1, noHardware: false);

		using var scanDone = new ManualResetEventSlim(false);
		instance.ScanCompleted += (_, _) => scanDone.Set();
		instance.StartScan(new List<string> { filePath }, 1, TimeSpan.Zero, TimeSpan.Zero, 0, new List<string>(), 0, false);
		scanDone.Wait(TimeSpan.FromSeconds(30)).ShouldBeTrue();
		return instance.Titles.TitleList.FirstOrDefault();
	}

	private static string FindLibDirectory()
	{
		DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null)
		{
			string candidate = Path.Combine(dir.FullName, "Lib", "hb.dll");
			if (File.Exists(candidate))
			{
				return Path.GetDirectoryName(candidate);
			}

			dir = dir.Parent;
		}

		return null;
	}
}
