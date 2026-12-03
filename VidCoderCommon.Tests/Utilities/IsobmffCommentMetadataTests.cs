using System;
using System.Buffers.Binary;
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
public class IsobmffCommentMetadataTests
{
	private const string SampleMultilineNote =
		"Line 1: Gallery note\nLine 2: Привет мир 🚀 日本語\r\nLine 3: Quotes \"double\" 'single' & <tag> 100%";

	// Minimal valid 5-frame 64x64 H.264 MP4 (no udta box) used for self-contained ISOBMFF & HandBrake re-encode tests.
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
		this.tempDir = Path.Combine(Path.GetTempPath(), "VidCoderMetaTests_" + Guid.NewGuid().ToString("N"));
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
	public void PreserveCommentMetadata_WritesUtf8MultilineComment_WhenMissingInOutput()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));
		File.WriteAllBytes(outPath, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
		Encoding.UTF8.GetString(result.CommentUtf8).ShouldBe(SampleMultilineNote);
	}

	[TestMethod]
	public void PreserveCommentMetadata_FallsBackToDescription_WhenCommentMissing()
	{
		string srcPath = Path.Combine(this.tempDir, "src_desc.mp4");
		string outPath = Path.Combine(this.tempDir, "out_desc.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["desc"] = (1, noteBytes)
		}));
		File.WriteAllBytes(outPath, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
		result.DescriptionUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_TranscodesUtf16BeDataAtomToUtf8()
	{
		string srcPath = Path.Combine(this.tempDir, "src_utf16.mp4");
		string outPath = Path.Combine(this.tempDir, "out_utf16.mp4");

		byte[] utf16Bytes = Encoding.BigEndianUnicode.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (2, utf16Bytes)
		}));
		File.WriteAllBytes(outPath, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		Encoding.UTF8.GetString(result.CommentUtf8).ShouldBe(SampleMultilineNote);
	}

	[TestMethod]
	public void PreserveCommentMetadata_ReadsMoovMetaWithoutUdta_AndWritesStandardUdtaMetaIlst()
	{
		string srcPath = Path.Combine(this.tempDir, "src_qt.mov");
		string outPath = Path.Combine(this.tempDir, "out_qt.mov");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithDirectMoovMeta(noteBytes));
		File.WriteAllBytes(outPath, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mov", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_PreservesExistingSiblingAtomsInUdtaMetaIlst()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		byte[] toolBytes = Encoding.UTF8.GetBytes("HandBrake 1.11.2");
		byte[] titleBytes = Encoding.UTF8.GetBytes("Test Title");
		byte[] oldCommentBytes = Encoding.UTF8.GetBytes("Stale comment");

		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));
		File.WriteAllBytes(outPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9too"] = (1, toolBytes),
			["\u00A9nam"] = (1, titleBytes),
			["\u00A9cmt"] = (1, oldCommentBytes)
		}));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);

		byte[] outBytes = File.ReadAllBytes(outPath);
		ExtractIlstTextItem(outBytes, "\u00A9too").ShouldBe(toolBytes);
		ExtractIlstTextItem(outBytes, "\u00A9nam").ShouldBe(titleBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_FaststartMoovBeforeMdat_UpdatesChunkOffsets()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out_faststart.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));

		byte[] faststartOut = BuildFaststartMp4(freePaddingSize: 0);
		uint oldStcoOffset = ReadFirstStcoOffset(faststartOut);
		File.WriteAllBytes(outPath, faststartOut);

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		byte[] patchedBytes = File.ReadAllBytes(outPath);
		long sizeDiff = patchedBytes.Length - faststartOut.Length;
		sizeDiff.ShouldBeGreaterThan(0);

		uint newStcoOffset = ReadFirstStcoOffset(patchedBytes);
		((long)newStcoOffset - oldStcoOffset).ShouldBe(sizeDiff);

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_FaststartWithAdjacentFreeBox_AbsorbsGrowthInPlace()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out_faststart_free.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));

		byte[] faststartWithFree = BuildFaststartMp4(freePaddingSize: 512);
		uint oldStcoOffset = ReadFirstStcoOffset(faststartWithFree);
		File.WriteAllBytes(outPath, faststartWithFree);

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		byte[] patchedBytes = File.ReadAllBytes(outPath);
		patchedBytes.Length.ShouldBe(faststartWithFree.Length);
		ReadFirstStcoOffset(patchedBytes).ShouldBe(oldStcoOffset);

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_Supports64BitBoxSizesAndZeroSizeEofBox()
	{
		string srcPath = Path.Combine(this.tempDir, "src_64.mp4");
		string outPath = Path.Combine(this.tempDir, "out_eof0.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4With64BitBoxes(noteBytes));
		File.WriteAllBytes(outPath, ConvertBaseToZeroSizeEofMoov(Convert.FromBase64String(MinimalMp4Base64)));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void PreserveCommentMetadata_NoOpWhenOutputAlreadyMatchesByteForByte()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out.mp4");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		byte[] fileBytes = BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		});
		File.WriteAllBytes(srcPath, fileBytes);
		File.WriteAllBytes(outPath, fileBytes);

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

		updated.ShouldBeFalse();
	}

	[TestMethod]
	public void PreserveCommentMetadata_SkipsMkvAndNonMp4Outputs()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string outPath = Path.Combine(this.tempDir, "out.mkv");

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));

		byte[] ebmlStub = { 0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01 };
		File.WriteAllBytes(outPath, ebmlStub);

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mkv", outPath);

		updated.ShouldBeFalse();
		File.ReadAllBytes(outPath).ShouldBe(ebmlStub);
	}

	[TestMethod]
	public void PreserveCommentMetadata_SupportsPartAtEndFilenameWithFinalMp4Extension()
	{
		string srcPath = Path.Combine(this.tempDir, "src.mp4");
		string finalPath = Path.Combine(this.tempDir, "out.mp4");
		string partPath = finalPath + ".part";

		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));
		File.WriteAllBytes(partPath, Convert.FromBase64String(MinimalMp4Base64));

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, partPath, containerName: null, finalOutputPath: finalPath);

		updated.ShouldBeTrue();
		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(partPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void ReEncode_Mp4ToMp4_StandardAndFaststart_PreservesMultilineUtf8Comment()
	{
		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		string srcPath = Path.Combine(this.tempDir, "reencode_src.mp4");
		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));

		foreach (bool optimize in new[] { false, true })
		{
			string outPath = Path.Combine(this.tempDir, $"reencode_out_{(optimize ? "opt" : "std")}.mp4");
			RunHandBrakeEncode(srcPath, outPath, "av_mp4", optimize, passThroughMetadata: true);

			IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);

			IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
			result.ShouldNotBeNull();
			result.CommentUtf8.ShouldBe(noteBytes);
			Encoding.UTF8.GetString(result.CommentUtf8).ShouldBe(SampleMultilineNote);
		}
	}

	[TestMethod]
	public void ReEncode_Mp4DescOnlyToMp4_PopulatesCommentFromDescription()
	{
		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		string srcPath = Path.Combine(this.tempDir, "reencode_desc_src.mp4");
		string outPath = Path.Combine(this.tempDir, "reencode_desc_out.mp4");

		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["desc"] = (1, noteBytes)
		}));

		RunHandBrakeEncode(srcPath, outPath, "av_mp4", optimize: false, passThroughMetadata: true);

		// HandBrake writes 'desc' only; our post-encode step copies desc fallback into ©cmt.
		IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath).CommentUtf8.ShouldBeNull();

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mp4", outPath);
		updated.ShouldBeTrue();

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
		result.DescriptionUtf8.ShouldBe(noteBytes);
	}

	[TestMethod]
	public void ReEncode_Mp4ToMov_RestoresStrippedCommentAndDescription()
	{
		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		byte[] descBytes = Encoding.UTF8.GetBytes("Fallback description\nSecond line");
		string srcPath = Path.Combine(this.tempDir, "reencode_mov_src.mp4");
		string outPath = Path.Combine(this.tempDir, "reencode_mov_out.mov");

		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes),
			["desc"] = (1, descBytes)
		}));

		RunHandBrakeEncode(srcPath, outPath, "av_mov", optimize: true, passThroughMetadata: true);

		// HandBrake's av_mov muxer strips udta/meta/ilst completely.
		IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath).ShouldBeNull();

		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mov", outPath);
		updated.ShouldBeTrue();

		IsobmffCommentMetadata.CommentMetadata result = IsobmffCommentMetadata.ReadOutputCommentMetadata(outPath);
		result.ShouldNotBeNull();
		result.CommentUtf8.ShouldBe(noteBytes);
		result.DescriptionUtf8.ShouldBe(descBytes);

		// Verify the patched MOV remains cleanly scannable by HandBrake.
		SourceTitle rescanned = ScanFirstTitle(outPath);
		rescanned.ShouldNotBeNull();
	}

	[TestMethod]
	public void ReEncode_Mp4ToMkv_SkipsSafely()
	{
		byte[] noteBytes = Encoding.UTF8.GetBytes(SampleMultilineNote);
		string srcPath = Path.Combine(this.tempDir, "reencode_mkv_src.mp4");
		string outPath = Path.Combine(this.tempDir, "reencode_mkv_out.mkv");

		File.WriteAllBytes(srcPath, BuildMp4WithUdtaMeta(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, noteBytes)
		}));

		RunHandBrakeEncode(srcPath, outPath, "av_mkv", optimize: false, passThroughMetadata: true);

		byte[] beforeBytes = File.ReadAllBytes(outPath);
		bool updated = IsobmffCommentMetadata.PreserveCommentMetadata(srcPath, outPath, "av_mkv", outPath);

		updated.ShouldBeFalse();
		File.ReadAllBytes(outPath).ShouldBe(beforeBytes);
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

	private static byte[] BuildMp4WithUdtaMeta(IDictionary<string, (uint DataType, byte[] Bytes)> items)
	{
		byte[] baseMp4 = Convert.FromBase64String(MinimalMp4Base64);
		byte[] metaBox = BuildMetaBox(items);
		byte[] udtaBox = MakeBox("udta", metaBox);
		return AppendBoxToMoov(baseMp4, udtaBox);
	}

	private static byte[] BuildMp4WithDirectMoovMeta(byte[] commentUtf8)
	{
		byte[] baseMp4 = Convert.FromBase64String(MinimalMp4Base64);
		byte[] metaBox = BuildMetaBox(new Dictionary<string, (uint DataType, byte[] Bytes)>
		{
			["\u00A9cmt"] = (1, commentUtf8)
		});
		return AppendBoxToMoov(baseMp4, metaBox);
	}

	private static byte[] BuildMp4With64BitBoxes(byte[] commentUtf8)
	{
		byte[] baseMp4 = Convert.FromBase64String(MinimalMp4Base64);
		byte[] dataPayload = new byte[8 + commentUtf8.Length];
		BinaryPrimitives.WriteUInt32BigEndian(dataPayload.AsSpan(0, 4), 1);
		commentUtf8.CopyTo(dataPayload, 8);
		byte[] dataBox = MakeBox64("data", dataPayload);
		byte[] cmtBox = MakeBox64("\u00A9cmt", dataBox);
		byte[] ilstBox = MakeBox64("ilst", cmtBox);

		byte[] hdlrPayload = new byte[25];
		Encoding.Latin1.GetBytes("mdirappl").CopyTo(hdlrPayload, 8);
		byte[] hdlrBox = MakeBox("hdlr", hdlrPayload);

		byte[] metaBox = MakeBox64("meta", Concat(new byte[4], hdlrBox, ilstBox));
		byte[] udtaBox = MakeBox64("udta", metaBox);
		return AppendBoxToMoov(baseMp4, udtaBox, use64BitMoov: true);
	}

	private static byte[] ConvertBaseToZeroSizeEofMoov(byte[] mp4)
	{
		(int moovOffset, int moovSize) = FindTopLevelBox(mp4, "moov");
		byte[] result = (byte[])mp4.Clone();
		BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(moovOffset, 4), 0);
		return result;
	}

	private static byte[] BuildFaststartMp4(int freePaddingSize)
	{
		byte[] baseMp4 = Convert.FromBase64String(MinimalMp4Base64);
		(int ftypOffset, int ftypSize) = FindTopLevelBox(baseMp4, "ftyp");
		(int mdatOffset, int mdatSize) = FindTopLevelBox(baseMp4, "mdat");
		(int moovOffset, int moovSize) = FindTopLevelBox(baseMp4, "moov");

		byte[] ftyp = baseMp4.AsSpan(ftypOffset, ftypSize).ToArray();
		byte[] mdat = baseMp4.AsSpan(mdatOffset, mdatSize).ToArray();
		byte[] moov = baseMp4.AsSpan(moovOffset, moovSize).ToArray();
		byte[] freeBox = freePaddingSize > 0 ? MakeBox("free", new byte[freePaddingSize - 8]) : Array.Empty<byte>();

		int newMdatOffset = ftyp.Length + moov.Length + freeBox.Length;
		int stcoDelta = newMdatOffset - mdatOffset;
		ShiftAllStcoInBytes(moov, stcoDelta);

		return Concat(ftyp, moov, freeBox, mdat);
	}

	private static void ShiftAllStcoInBytes(byte[] buffer, int delta)
	{
		for (int i = 0; i <= buffer.Length - 16; i++)
		{
			if (buffer[i] == (byte)'s' && buffer[i + 1] == (byte)'t' && buffer[i + 2] == (byte)'c' && buffer[i + 3] == (byte)'o')
			{
				uint count = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(i + 8, 4));
				for (int j = 0; j < count; j++)
				{
					int pos = i + 12 + j * 4;
					uint val = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(pos, 4));
					BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(pos, 4), (uint)(val + delta));
				}
			}
		}
	}

	private static uint ReadFirstStcoOffset(byte[] buffer)
	{
		for (int i = 0; i <= buffer.Length - 16; i++)
		{
			if (buffer[i] == (byte)'s' && buffer[i + 1] == (byte)'t' && buffer[i + 2] == (byte)'c' && buffer[i + 3] == (byte)'o')
			{
				return BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(i + 12, 4));
			}
		}

		throw new InvalidOperationException("stco not found");
	}

	private static byte[] ExtractIlstTextItem(byte[] mp4, string fourCc)
	{
		byte[] target = Encoding.Latin1.GetBytes(fourCc);
		for (int i = 0; i <= mp4.Length - 16; i++)
		{
			if (mp4[i + 4] == target[0] && mp4[i + 5] == target[1] && mp4[i + 6] == target[2] && mp4[i + 7] == target[3])
			{
				int boxSize = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(i, 4));
				int dataStart = i + 8;
				if (dataStart + 16 <= i + boxSize)
				{
					int dataSize = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(dataStart, 4));
					return mp4.AsSpan(dataStart + 16, dataSize - 16).ToArray();
				}
			}
		}

		return null;
	}

	private static byte[] BuildMetaBox(IDictionary<string, (uint DataType, byte[] Bytes)> items)
	{
		var itemBoxes = new List<byte[]>();
		foreach (var kvp in items)
		{
			byte[] dataPayload = new byte[8 + kvp.Value.Bytes.Length];
			BinaryPrimitives.WriteUInt32BigEndian(dataPayload.AsSpan(0, 4), kvp.Value.DataType);
			kvp.Value.Bytes.CopyTo(dataPayload, 8);
			byte[] dataBox = MakeBox("data", dataPayload);
			itemBoxes.Add(MakeBox(kvp.Key, dataBox));
		}

		byte[] ilstBox = MakeBox("ilst", Concat(itemBoxes.ToArray()));
		byte[] hdlrPayload = new byte[25];
		Encoding.Latin1.GetBytes("mdirappl").CopyTo(hdlrPayload, 8);
		byte[] hdlrBox = MakeBox("hdlr", hdlrPayload);
		return MakeBox("meta", Concat(new byte[4], hdlrBox, ilstBox));
	}

	private static byte[] AppendBoxToMoov(byte[] mp4, byte[] boxToAppend, bool use64BitMoov = false)
	{
		(int moovOffset, int moovSize) = FindTopLevelBox(mp4, "moov");
		byte[] moovPayload = Concat(mp4.AsSpan(moovOffset + 8, moovSize - 8).ToArray(), boxToAppend);
		byte[] newMoov = use64BitMoov ? MakeBox64("moov", moovPayload) : MakeBox("moov", moovPayload);

		return Concat(
			mp4.AsSpan(0, moovOffset).ToArray(),
			newMoov,
			mp4.AsSpan(moovOffset + moovSize).ToArray());
	}

	private static (int Offset, int Size) FindTopLevelBox(byte[] mp4, string fourCc)
	{
		byte[] target = Encoding.Latin1.GetBytes(fourCc);
		int pos = 0;
		while (pos + 8 <= mp4.Length)
		{
			int size = (int)BinaryPrimitives.ReadUInt32BigEndian(mp4.AsSpan(pos, 4));
			if (mp4[pos + 4] == target[0] && mp4[pos + 5] == target[1] && mp4[pos + 6] == target[2] && mp4[pos + 7] == target[3])
			{
				return (pos, size);
			}

			pos += size;
		}

		throw new InvalidOperationException($"Top-level box '{fourCc}' not found.");
	}

	private static byte[] MakeBox(string fourCc, byte[] payload)
	{
		byte[] box = new byte[8 + payload.Length];
		BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
		Encoding.Latin1.GetBytes(fourCc).CopyTo(box, 4);
		payload.CopyTo(box, 8);
		return box;
	}

	private static byte[] MakeBox64(string fourCc, byte[] payload)
	{
		byte[] box = new byte[16 + payload.Length];
		BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 1);
		Encoding.Latin1.GetBytes(fourCc).CopyTo(box, 4);
		BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(8, 8), (ulong)box.Length);
		payload.CopyTo(box, 16);
		return box;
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
}
