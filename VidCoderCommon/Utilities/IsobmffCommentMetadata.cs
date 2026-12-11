using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VidCoderCommon.Utilities;

/// <summary>
/// Reads and preserves UTF-8 comment (<c>©cmt</c> / Matroska <c>COMMENT</c> / <c>SUMMARY</c>) and
/// description (<c>desc</c> / Matroska <c>DESCRIPTION</c>) metadata across MP4/M4V/MOV re-encodes.
/// </summary>
public static class IsobmffCommentMetadata
{
	private const uint TypeFtyp = 0x66747970; // 'ftyp'
	private const uint TypeMoov = 0x6D6F6F76; // 'moov'
	private const uint TypeMdat = 0x6D646174; // 'mdat'
	private const uint TypeFree = 0x66726565; // 'free'
	private const uint TypeSkip = 0x736B6970; // 'skip'
	private const uint TypeWide = 0x77696465; // 'wide'
	private const uint TypePnot = 0x706E6F74; // 'pnot'
	private const uint TypeUuid = 0x75756964; // 'uuid'
	private const uint TypeMoof = 0x6D6F6F66; // 'moof'
	private const uint TypeStyp = 0x73747970; // 'styp'
	private const uint TypeUdta = 0x75647461; // 'udta'
	private const uint TypeMeta = 0x6D657461; // 'meta'
	private const uint TypeHdlr = 0x68646C72; // 'hdlr'
	private const uint TypeIlst = 0x696C7374; // 'ilst'
	private const uint TypeData = 0x64617461; // 'data'
	private const uint TypeCmt = 0xA9636D74;  // '©cmt'
	private const uint TypeDesc = 0x64657363; // 'desc'
	private const uint TypeTrak = 0x7472616B; // 'trak'
	private const uint TypeMdia = 0x6D646961; // 'mdia'
	private const uint TypeMinf = 0x6D696E66; // 'minf'
	private const uint TypeStbl = 0x7374626C; // 'stbl'
	private const uint TypeStco = 0x7374636F; // 'stco'
	private const uint TypeCo64 = 0x636F3634; // 'co64'

	private const uint TypeMdir = 0x6D646972; // 'mdir'
	private const uint TypeAppl = 0x6170706C; // 'appl'

	private const uint DataTypeMask = 0x00FFFFFF;
	private const uint DataTypeUtf8 = 1;
	private const uint DataTypeUtf16Be = 2;

	private const int StreamCopyBufferSize = 1024 * 1024;

	/// <summary>
	/// Holds UTF-8 payloads read from ISOBMFF comment/description atoms.
	/// </summary>
	public sealed record CommentMetadata(byte[] CommentUtf8, byte[] DescriptionUtf8);

	private readonly record struct TopLevelBox(long Offset, long Size, int HeaderSize, uint Type);

	private readonly record struct MemoryBox(int Offset, int Size, int HeaderSize, uint Type)
	{
		public int PayloadOffset => this.Offset + this.HeaderSize;
		public int PayloadLength => this.Size - this.HeaderSize;
	}

	/// <summary>
	/// Returns true when the encode output targets an MP4/M4V/MOV ISOBMFF container.
	/// </summary>
	public static bool IsMp4FamilyOutput(string containerName, string finalOutputPath)
	{
		if (!string.IsNullOrWhiteSpace(containerName))
		{
			return containerName.Equals("av_mp4", StringComparison.OrdinalIgnoreCase)
				|| containerName.Equals("av_mov", StringComparison.OrdinalIgnoreCase);
		}

		if (string.IsNullOrWhiteSpace(finalOutputPath))
		{
			return false;
		}

		string extension = Path.GetExtension(finalOutputPath);
		return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
			|| extension.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
			|| extension.Equals(".mov", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Preserves <c>moov/udta/meta/ilst/©cmt</c> (falling back to <c>desc</c>) and <c>desc</c> (when present)
	/// from <paramref name="sourcePath"/> into <paramref name="outputPath"/>.
	/// </summary>
	/// <returns>True if the output file was updated; false if skipped or already matching byte-for-byte.</returns>
	public static bool PreserveCommentMetadata(
		string sourcePath,
		string outputPath,
		string containerName = null,
		string finalOutputPath = null)
	{
		if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(outputPath))
		{
			return false;
		}

		if (!IsMp4FamilyOutput(containerName, finalOutputPath ?? outputPath))
		{
			return false;
		}

		if (!File.Exists(sourcePath) || !File.Exists(outputPath))
		{
			return false;
		}

		CommentMetadata sourceMetadata = ReadSourceCommentMetadata(sourcePath);
		if (sourceMetadata == null)
		{
			return false;
		}

		byte[] desiredCommentUtf8 = sourceMetadata.CommentUtf8 is { Length: > 0 }
			? sourceMetadata.CommentUtf8
			: sourceMetadata.DescriptionUtf8 is { Length: > 0 } ? sourceMetadata.DescriptionUtf8 : null;
		byte[] desiredDescriptionUtf8 = sourceMetadata.DescriptionUtf8 is { Length: > 0 }
			? sourceMetadata.DescriptionUtf8
			: null;
		if (desiredCommentUtf8 == null && desiredDescriptionUtf8 == null)
		{
			return false;
		}

		return WriteCommentMetadata(outputPath, desiredCommentUtf8, desiredDescriptionUtf8);
	}

	/// <summary>
	/// Reads <c>©cmt</c>/<c>desc</c> (from ISOBMFF sources) or container-level <c>COMMENT</c>/<c>SUMMARY</c>/<c>DESCRIPTION</c>
	/// (from Matroska/WebM sources) UTF-8 payloads.
	/// </summary>
	public static CommentMetadata ReadSourceCommentMetadata(string sourcePath)
	{
		using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		if (MatroskaCommentMetadata.IsMatroskaStream(stream))
		{
			return MatroskaCommentMetadata.ReadCommentMetadata(stream);
		}

		stream.Seek(0, SeekOrigin.Begin);
		if (!TryReadMoovBox(stream, out _, out byte[] moovBytes, out int moovHeaderSize))
		{
			return null;
		}

		return ReadCommentMetadataFromMoov(moovBytes, moovHeaderSize);
	}

	/// <summary>
	/// Reads <c>©cmt</c> and <c>desc</c> UTF-8 payloads directly from an MP4/M4V/MOV file's <c>moov/udta/meta/ilst</c>.
	/// </summary>
	public static CommentMetadata ReadOutputCommentMetadata(string outputPath)
	{
		using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		if (!TryReadMoovBox(stream, out _, out byte[] moovBytes, out int moovHeaderSize))
		{
			return null;
		}

		return ReadCommentMetadataFromMoov(moovBytes, moovHeaderSize, checkMoovMetaFallback: false);
	}

	/// <summary>
	/// Ensures the output ISOBMFF file has the specified UTF-8 <c>©cmt</c> (and optional <c>desc</c>) atoms
	/// inside <c>moov/udta/meta/ilst</c>. Returns true if the file was modified.
	/// </summary>
	public static bool WriteCommentMetadata(string outputPath, byte[] commentUtf8, byte[] descriptionUtf8 = null)
	{
		if (commentUtf8 == null && descriptionUtf8 == null)
		{
			return false;
		}

		List<TopLevelBox> topLevelBoxes;
		TopLevelBox moovBox;
		byte[] oldMoovBytes;
		long fileLength;

		using (var readStream = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
		{
			fileLength = readStream.Length;
			if (!TryScanTopLevelBoxes(readStream, out topLevelBoxes, out moovBox))
			{
				return false;
			}

			if (moovBox.Size > int.MaxValue)
			{
				throw new InvalidDataException("moov box exceeds maximum supported in-memory size.");
			}

			oldMoovBytes = new byte[moovBox.Size];
			readStream.Seek(moovBox.Offset, SeekOrigin.Begin);
			ReadExactly(readStream, oldMoovBytes);
		}

		// Fast path: if output already has byte-identical ©cmt (and desc when requested), avoid rewriting.
		CommentMetadata existing = ReadCommentMetadataFromMoov(oldMoovBytes, moovBox.HeaderSize, checkMoovMetaFallback: false);
		if (IsMatchingPayload(existing?.CommentUtf8, commentUtf8)
			&& (descriptionUtf8 == null || IsMatchingPayload(existing?.DescriptionUtf8, descriptionUtf8)))
		{
			return false;
		}

		byte[] newMoovBytes = BuildUpdatedMoov(oldMoovBytes, moovBox.HeaderSize, commentUtf8, descriptionUtf8);
		ApplyUpdatedMoov(outputPath, topLevelBoxes, moovBox, fileLength, newMoovBytes);
		return true;
	}

	private static bool IsMatchingPayload(byte[] existing, byte[] desired)
	{
		if (desired == null)
		{
			return true;
		}

		return existing != null && existing.AsSpan().SequenceEqual(desired);
	}

	private static CommentMetadata ReadCommentMetadataFromMoov(
		byte[] moovBytes,
		int moovHeaderSize,
		bool checkMoovMetaFallback = true)
	{
		ReadOnlySpan<byte> moovSpan = moovBytes;
		int moovEnd = moovBytes.Length;

		byte[] cmt = null;
		byte[] desc = null;

		foreach (MemoryBox child in EnumerateMemoryBoxes(moovSpan, moovHeaderSize, moovEnd))
		{
			if (child.Type == TypeUdta)
			{
				foreach (MemoryBox udtaChild in EnumerateMemoryBoxes(moovSpan, child.PayloadOffset, child.Offset + child.Size))
				{
					if (udtaChild.Type == TypeMeta)
					{
						ExtractFromMeta(moovSpan, udtaChild, ref cmt, ref desc);
					}
				}
			}
		}

		if (checkMoovMetaFallback && (cmt == null || desc == null))
		{
			foreach (MemoryBox child in EnumerateMemoryBoxes(moovSpan, moovHeaderSize, moovEnd))
			{
				if (child.Type == TypeMeta)
				{
					ExtractFromMeta(moovSpan, child, ref cmt, ref desc);
				}
			}
		}

		if (cmt == null && desc == null)
		{
			return null;
		}

		return new CommentMetadata(cmt, desc);
	}

	private static void ExtractFromMeta(
		ReadOnlySpan<byte> buffer,
		MemoryBox metaBox,
		ref byte[] cmt,
		ref byte[] desc)
	{
		int metaEnd = metaBox.Offset + metaBox.Size;
		if (!TryGetMetaChildrenStart(buffer, metaBox.PayloadOffset, metaEnd, out int childrenStart))
		{
			return;
		}

		foreach (MemoryBox metaChild in EnumerateMemoryBoxes(buffer, childrenStart, metaEnd))
		{
			if (metaChild.Type != TypeIlst)
			{
				continue;
			}

			foreach (MemoryBox itemBox in EnumerateMemoryBoxes(buffer, metaChild.PayloadOffset, metaChild.Offset + metaChild.Size))
			{
				if (itemBox.Type == TypeCmt && (cmt == null || cmt.Length == 0))
				{
					byte[] extracted = ExtractDataTextUtf8(buffer, itemBox.PayloadOffset, itemBox.Offset + itemBox.Size);
					if (extracted != null && (cmt == null || extracted.Length > 0))
					{
						cmt = extracted;
					}
				}
				else if (itemBox.Type == TypeDesc && (desc == null || desc.Length == 0))
				{
					byte[] extracted = ExtractDataTextUtf8(buffer, itemBox.PayloadOffset, itemBox.Offset + itemBox.Size);
					if (extracted != null && (desc == null || extracted.Length > 0))
					{
						desc = extracted;
					}
				}
			}
		}
	}

	private static bool TryGetMetaChildrenStart(ReadOnlySpan<byte> buffer, int payloadOffset, int metaEnd, out int childrenStart)
	{
		// Standard ISO/iTunes 'meta' is a FullBox: 4 bytes of version + flags before child boxes.
		if (payloadOffset + 4 <= metaEnd)
		{
			int standardStart = payloadOffset + 4;
			if (standardStart == metaEnd || LooksLikeBoxSequence(buffer, standardStart, metaEnd))
			{
				childrenStart = standardStart;
				return true;
			}
		}

		// Non-standard QuickTime 'meta' without FullBox header fallback.
		if (LooksLikeBoxSequence(buffer, payloadOffset, metaEnd))
		{
			childrenStart = payloadOffset;
			return true;
		}

		childrenStart = 0;
		return false;
	}

	private static bool LooksLikeBoxSequence(ReadOnlySpan<byte> buffer, int offset, int end)
	{
		if (offset + 8 > end)
		{
			return false;
		}

		return TryReadMemoryBoxHeader(buffer, offset, end, out MemoryBox firstBox)
			&& firstBox.Offset + firstBox.Size <= end;
	}

	private static byte[] ExtractDataTextUtf8(ReadOnlySpan<byte> buffer, int start, int end)
	{
		foreach (MemoryBox child in EnumerateMemoryBoxes(buffer, start, end))
		{
			if (child.Type != TypeData)
			{
				continue;
			}

			// 'data' payload: 4-byte type indicator + 4-byte locale + value bytes
			if (child.PayloadLength < 8)
			{
				continue;
			}

			uint typeIndicator = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(child.PayloadOffset, 4)) & DataTypeMask;
			ReadOnlySpan<byte> valueSpan = buffer.Slice(child.PayloadOffset + 8, child.PayloadLength - 8);

			if (typeIndicator == DataTypeUtf8)
			{
				return valueSpan.ToArray();
			}

			if (typeIndicator == DataTypeUtf16Be)
			{
				string decoded = Encoding.BigEndianUnicode.GetString(valueSpan);
				return Encoding.UTF8.GetBytes(decoded);
			}
		}

		return null;
	}

	private static byte[] BuildUpdatedMoov(
		byte[] oldMoovBytes,
		int oldMoovHeaderSize,
		byte[] commentUtf8,
		byte[] descriptionUtf8)
	{
		ReadOnlySpan<byte> moovSpan = oldMoovBytes;
		int moovEnd = oldMoovBytes.Length;

		var moovChildren = new List<byte[]>();
		MemoryBox? existingUdta = null;

		foreach (MemoryBox child in EnumerateMemoryBoxes(moovSpan, oldMoovHeaderSize, moovEnd))
		{
			if (child.Type == TypeUdta && existingUdta == null)
			{
				existingUdta = child;
			}
			else
			{
				moovChildren.Add(moovSpan.Slice(child.Offset, child.Size).ToArray());
			}
		}

		byte[] updatedUdta = BuildUpdatedUdta(moovSpan, existingUdta, commentUtf8, descriptionUtf8);
		moovChildren.Add(updatedUdta);

		return BuildContainerBox(TypeMoov, moovChildren);
	}

	private static byte[] BuildUpdatedUdta(
		ReadOnlySpan<byte> moovSpan,
		MemoryBox? existingUdta,
		byte[] commentUtf8,
		byte[] descriptionUtf8)
	{
		var udtaChildren = new List<byte[]>();
		MemoryBox? existingMeta = null;

		if (existingUdta.HasValue)
		{
			MemoryBox udta = existingUdta.Value;
			int udtaEnd = udta.Offset + udta.Size;
			foreach (MemoryBox child in EnumerateMemoryBoxes(moovSpan, udta.PayloadOffset, udtaEnd))
			{
				if (child.Type == TypeMeta && existingMeta == null)
				{
					existingMeta = child;
				}
				else if (child.Type != TypeMeta)
				{
					udtaChildren.Add(moovSpan.Slice(child.Offset, child.Size).ToArray());
				}
			}
		}

		byte[] updatedMeta = BuildUpdatedMeta(moovSpan, existingMeta, commentUtf8, descriptionUtf8);
		udtaChildren.Add(updatedMeta);

		return BuildContainerBox(TypeUdta, udtaChildren);
	}

	private static byte[] BuildUpdatedMeta(
		ReadOnlySpan<byte> moovSpan,
		MemoryBox? existingMeta,
		byte[] commentUtf8,
		byte[] descriptionUtf8)
	{
		byte[] versionFlags = new byte[4];
		var metaChildren = new List<byte[]>();
		bool hasHdlr = false;
		MemoryBox? existingIlst = null;

		if (existingMeta.HasValue)
		{
			MemoryBox meta = existingMeta.Value;
			int metaEnd = meta.Offset + meta.Size;
			if (TryGetMetaChildrenStart(moovSpan, meta.PayloadOffset, metaEnd, out int childrenStart))
			{
				if (childrenStart - meta.PayloadOffset == 4)
				{
					versionFlags = moovSpan.Slice(meta.PayloadOffset, 4).ToArray();
				}

				foreach (MemoryBox child in EnumerateMemoryBoxes(moovSpan, childrenStart, metaEnd))
				{
					if (child.Type == TypeIlst && existingIlst == null)
					{
						existingIlst = child;
					}
					else if (child.Type != TypeIlst)
					{
						if (child.Type == TypeHdlr)
						{
							hasHdlr = true;
						}

						metaChildren.Add(moovSpan.Slice(child.Offset, child.Size).ToArray());
					}
				}
			}
		}

		if (!hasHdlr)
		{
			metaChildren.Insert(0, BuildItunesHdlrBox());
		}

		byte[] updatedIlst = BuildUpdatedIlst(moovSpan, existingIlst, commentUtf8, descriptionUtf8);
		metaChildren.Add(updatedIlst);

		var allMetaParts = new List<byte[]>(1 + metaChildren.Count) { versionFlags };
		allMetaParts.AddRange(metaChildren);
		return BuildContainerBox(TypeMeta, allMetaParts);
	}

	private static byte[] BuildUpdatedIlst(
		ReadOnlySpan<byte> moovSpan,
		MemoryBox? existingIlst,
		byte[] commentUtf8,
		byte[] descriptionUtf8)
	{
		var ilstChildren = new List<byte[]>();

		if (existingIlst.HasValue)
		{
			MemoryBox ilst = existingIlst.Value;
			int ilstEnd = ilst.Offset + ilst.Size;
			foreach (MemoryBox item in EnumerateMemoryBoxes(moovSpan, ilst.PayloadOffset, ilstEnd))
			{
				if (item.Type == TypeCmt && commentUtf8 != null)
				{
					continue;
				}

				if (item.Type == TypeDesc && descriptionUtf8 != null)
				{
					continue;
				}

				ilstChildren.Add(moovSpan.Slice(item.Offset, item.Size).ToArray());
			}
		}

		if (commentUtf8 != null)
		{
			ilstChildren.Add(BuildTextMetadataItemBox(TypeCmt, commentUtf8));
		}

		if (descriptionUtf8 != null)
		{
			ilstChildren.Add(BuildTextMetadataItemBox(TypeDesc, descriptionUtf8));
		}

		return BuildContainerBox(TypeIlst, ilstChildren);
	}

	private static byte[] BuildItunesHdlrBox()
	{
		byte[] payload = new byte[25];
		// version/flags = 0, pre_defined = 0
		BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), TypeMdir);
		BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), TypeAppl);
		// remaining reserved + empty name byte = 0
		return BuildBox(TypeHdlr, payload);
	}

	private static byte[] BuildTextMetadataItemBox(uint itemType, byte[] utf8Bytes)
	{
		byte[] dataPayload = new byte[8 + utf8Bytes.Length];
		BinaryPrimitives.WriteUInt32BigEndian(dataPayload.AsSpan(0, 4), DataTypeUtf8);
		// bytes 4..7: locale = 0
		utf8Bytes.CopyTo(dataPayload, 8);

		byte[] dataBox = BuildBox(TypeData, dataPayload);
		return BuildBox(itemType, dataBox);
	}

	private static void ApplyUpdatedMoov(
		string outputPath,
		List<TopLevelBox> topLevelBoxes,
		TopLevelBox moovBox,
		long fileLength,
		byte[] newMoovBytes)
	{
		long moovEnd = moovBox.Offset + moovBox.Size;

		// Case 1: moov is the last top-level box in the file (typical non-faststart MP4/MOV).
		if (moovEnd == fileLength)
		{
			using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			stream.Seek(moovBox.Offset, SeekOrigin.Begin);
			stream.Write(newMoovBytes, 0, newMoovBytes.Length);
			stream.SetLength(moovBox.Offset + newMoovBytes.Length);
			return;
		}

		long delta = (long)newMoovBytes.Length - moovBox.Size;

		// Case 2a: Exact size match (no following boxes move).
		if (delta == 0)
		{
			using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			stream.Seek(moovBox.Offset, SeekOrigin.Begin);
			stream.Write(newMoovBytes, 0, newMoovBytes.Length);
			return;
		}

		int moovIndex = topLevelBoxes.FindIndex(b => b.Offset == moovBox.Offset);
		TopLevelBox? nextBox = moovIndex >= 0 && moovIndex + 1 < topLevelBoxes.Count
			? topLevelBoxes[moovIndex + 1]
			: null;

		// Case 2b: moov shrank by >= 8 bytes, or adjacent free/skip box can absorb delta without moving mdat.
		if (nextBox.HasValue && (nextBox.Value.Type == TypeFree || nextBox.Value.Type == TypeSkip))
		{
			long newFreeSize = nextBox.Value.Size - delta;
			if (newFreeSize == 0)
			{
				using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
				stream.Seek(moovBox.Offset, SeekOrigin.Begin);
				stream.Write(newMoovBytes, 0, newMoovBytes.Length);
				return;
			}

			if (newFreeSize >= 8)
			{
				byte[] freeBox = BuildEmptyFreeBox(nextBox.Value.Type, newFreeSize);
				using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
				stream.Seek(moovBox.Offset, SeekOrigin.Begin);
				stream.Write(newMoovBytes, 0, newMoovBytes.Length);
				stream.Write(freeBox, 0, freeBox.Length);
				return;
			}
		}

		if (delta < 0 && -delta >= 8)
		{
			byte[] freeBox = BuildEmptyFreeBox(TypeFree, -delta);
			using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			stream.Seek(moovBox.Offset, SeekOrigin.Begin);
			stream.Write(newMoovBytes, 0, newMoovBytes.Length);
			stream.Write(freeBox, 0, freeBox.Length);
			return;
		}

		// Case 3: moov precedes mdat and delta cannot be absorbed in-place -> shift chunk offsets and rewrite via temp file.
		byte[] shiftedMoov = ShiftChunkOffsetsForDelta(newMoovBytes, moovEnd, moovBox.Size);

		string tempPath = Path.Combine(
			Path.GetDirectoryName(outputPath) ?? string.Empty,
			$"{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");

		try
		{
			using (var src = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
			using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				CopyStreamRange(src, dst, 0, moovBox.Offset);
				dst.Write(shiftedMoov, 0, shiftedMoov.Length);
				CopyStreamRange(src, dst, moovEnd, fileLength - moovEnd);
			}

			File.Move(tempPath, outputPath, overwrite: true);
		}
		finally
		{
			if (File.Exists(tempPath))
			{
				try
				{
					File.Delete(tempPath);
				}
				catch
				{
					// Best-effort cleanup of temp file.
				}
			}
		}
	}

	private static byte[] ShiftChunkOffsetsForDelta(byte[] moovBytes, long oldMoovEnd, long oldMoovSize)
	{
		byte[] current = moovBytes;
		for (int pass = 0; pass < 4; pass++)
		{
			long delta = (long)current.Length - oldMoovSize;
			if (delta == 0)
			{
				return current;
			}

			(byte[] updated, bool sizeChanged) = ShiftChunkOffsetsInContainer(current, (ulong)oldMoovEnd, delta, isTopMoov: true);
			current = updated;
			if (!sizeChanged)
			{
				return current;
			}
		}

		throw new InvalidDataException("Failed to stabilize moov chunk offsets after stco->co64 upgrade.");
	}

	private static (byte[] BoxBytes, bool SizeChanged) ShiftChunkOffsetsInContainer(
		ReadOnlySpan<byte> containerBytes,
		ulong minOffsetToShift,
		long delta,
		bool isTopMoov)
	{
		if (!TryReadMemoryBoxHeader(containerBytes, 0, containerBytes.Length, out MemoryBox box))
		{
			return (containerBytes.ToArray(), false);
		}

		var children = new List<byte[]>();
		bool anyChildSizeChanged = false;

		foreach (MemoryBox child in EnumerateMemoryBoxes(containerBytes, box.PayloadOffset, box.Size))
		{
			ReadOnlySpan<byte> childSpan = containerBytes.Slice(child.Offset, child.Size);
			if (child.Type == TypeTrak || child.Type == TypeMdia || child.Type == TypeMinf || child.Type == TypeStbl)
			{
				(byte[] updatedChild, bool childSizeChanged) = ShiftChunkOffsetsInContainer(childSpan, minOffsetToShift, delta, isTopMoov: false);
				children.Add(updatedChild);
				if (childSizeChanged)
				{
					anyChildSizeChanged = true;
				}
			}
			else if (child.Type == TypeStco)
			{
				(byte[] updatedStco, bool upgraded) = ShiftStcoBox(childSpan, child.HeaderSize, minOffsetToShift, delta);
				children.Add(updatedStco);
				if (upgraded)
				{
					anyChildSizeChanged = true;
				}
			}
			else if (child.Type == TypeCo64)
			{
				children.Add(ShiftCo64Box(childSpan, child.HeaderSize, minOffsetToShift, delta));
			}
			else
			{
				children.Add(childSpan.ToArray());
			}
		}

		byte[] rebuilt = BuildContainerBox(box.Type, children);
		bool sizeChanged = anyChildSizeChanged || (isTopMoov && rebuilt.Length != containerBytes.Length);
		return (rebuilt, sizeChanged);
	}

	private static (byte[] BoxBytes, bool UpgradedToCo64) ShiftStcoBox(
		ReadOnlySpan<byte> stcoBytes,
		int headerSize,
		ulong minOffsetToShift,
		long delta)
	{
		if (stcoBytes.Length < headerSize + 8)
		{
			return (stcoBytes.ToArray(), false);
		}

		uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(stcoBytes.Slice(headerSize + 4, 4));
		int requiredLength = checked(headerSize + 8 + (int)entryCount * 4);
		if (stcoBytes.Length < requiredLength)
		{
			return (stcoBytes.ToArray(), false);
		}

		bool needsCo64 = false;
		var shiftedOffsets = new ulong[entryCount];
		for (int i = 0; i < entryCount; i++)
		{
			uint oldVal = BinaryPrimitives.ReadUInt32BigEndian(stcoBytes.Slice(headerSize + 8 + i * 4, 4));
			ulong newVal = oldVal >= minOffsetToShift ? (ulong)((long)oldVal + delta) : oldVal;
			shiftedOffsets[i] = newVal;
			if (newVal > uint.MaxValue)
			{
				needsCo64 = true;
			}
		}

		if (!needsCo64)
		{
			byte[] updated = stcoBytes.ToArray();
			for (int i = 0; i < entryCount; i++)
			{
				BinaryPrimitives.WriteUInt32BigEndian(updated.AsSpan(headerSize + 8 + i * 4, 4), (uint)shiftedOffsets[i]);
			}

			return (updated, false);
		}

		byte[] co64Payload = new byte[8 + entryCount * 8];
		stcoBytes.Slice(headerSize, 4).CopyTo(co64Payload.AsSpan(0, 4));
		BinaryPrimitives.WriteUInt32BigEndian(co64Payload.AsSpan(4, 4), entryCount);
		for (int i = 0; i < entryCount; i++)
		{
			BinaryPrimitives.WriteUInt64BigEndian(co64Payload.AsSpan(8 + i * 8, 8), shiftedOffsets[i]);
		}

		return (BuildBox(TypeCo64, co64Payload), true);
	}

	private static byte[] ShiftCo64Box(
		ReadOnlySpan<byte> co64Bytes,
		int headerSize,
		ulong minOffsetToShift,
		long delta)
	{
		if (co64Bytes.Length < headerSize + 8)
		{
			return co64Bytes.ToArray();
		}

		uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(co64Bytes.Slice(headerSize + 4, 4));
		int requiredLength = checked(headerSize + 8 + (int)entryCount * 8);
		if (co64Bytes.Length < requiredLength)
		{
			return co64Bytes.ToArray();
		}

		byte[] updated = co64Bytes.ToArray();
		for (int i = 0; i < entryCount; i++)
		{
			int pos = headerSize + 8 + i * 8;
			ulong oldVal = BinaryPrimitives.ReadUInt64BigEndian(co64Bytes.Slice(pos, 8));
			if (oldVal >= minOffsetToShift)
			{
				ulong newVal = checked((ulong)((long)oldVal + delta));
				BinaryPrimitives.WriteUInt64BigEndian(updated.AsSpan(pos, 8), newVal);
			}
		}

		return updated;
	}

	private static byte[] BuildEmptyFreeBox(uint type, long totalSize)
	{
		if (totalSize <= uint.MaxValue)
		{
			byte[] bytes = new byte[totalSize];
			BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), (uint)totalSize);
			BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), type);
			return bytes;
		}

		byte[] largeBytes = new byte[totalSize];
		BinaryPrimitives.WriteUInt32BigEndian(largeBytes.AsSpan(0, 4), 1);
		BinaryPrimitives.WriteUInt32BigEndian(largeBytes.AsSpan(4, 4), type);
		BinaryPrimitives.WriteUInt64BigEndian(largeBytes.AsSpan(8, 8), (ulong)totalSize);
		return largeBytes;
	}

	private static byte[] BuildBox(uint type, ReadOnlySpan<byte> payload)
	{
		long total32 = 8L + payload.Length;
		if (total32 <= uint.MaxValue)
		{
			byte[] result = new byte[total32];
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)total32);
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), type);
			payload.CopyTo(result.AsSpan(8));
			return result;
		}

		long total64 = 16L + payload.Length;
		byte[] largeResult = new byte[total64];
		BinaryPrimitives.WriteUInt32BigEndian(largeResult.AsSpan(0, 4), 1);
		BinaryPrimitives.WriteUInt32BigEndian(largeResult.AsSpan(4, 4), type);
		BinaryPrimitives.WriteUInt64BigEndian(largeResult.AsSpan(8, 8), (ulong)total64);
		payload.CopyTo(largeResult.AsSpan(16));
		return largeResult;
	}

	private static byte[] BuildContainerBox(uint type, IReadOnlyList<byte[]> parts)
	{
		long payloadLength = 0;
		for (int i = 0; i < parts.Count; i++)
		{
			payloadLength += parts[i].Length;
		}

		long total32 = 8L + payloadLength;
		int headerSize = total32 <= uint.MaxValue ? 8 : 16;
		byte[] result = new byte[headerSize + payloadLength];

		if (headerSize == 8)
		{
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)total32);
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), type);
		}
		else
		{
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), 1);
			BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), type);
			BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(8, 8), (ulong)(16L + payloadLength));
		}

		int offset = headerSize;
		for (int i = 0; i < parts.Count; i++)
		{
			byte[] part = parts[i];
			Buffer.BlockCopy(part, 0, result, offset, part.Length);
			offset += part.Length;
		}

		return result;
	}

	private static bool TryReadMoovBox(Stream stream, out TopLevelBox moovBox, out byte[] moovBytes, out int moovHeaderSize)
	{
		moovBytes = null;
		moovHeaderSize = 0;
		if (!TryScanTopLevelBoxes(stream, out _, out moovBox))
		{
			return false;
		}

		if (moovBox.Size > int.MaxValue)
		{
			return false;
		}

		moovBytes = new byte[moovBox.Size];
		stream.Seek(moovBox.Offset, SeekOrigin.Begin);
		ReadExactly(stream, moovBytes);
		moovHeaderSize = moovBox.HeaderSize;
		return true;
	}

	private static bool TryScanTopLevelBoxes(Stream stream, out List<TopLevelBox> boxes, out TopLevelBox moovBox)
	{
		boxes = new List<TopLevelBox>();
		moovBox = default;

		long fileLength = stream.Length;
		if (fileLength < 8)
		{
			return false;
		}

		Span<byte> header = stackalloc byte[16];
		long offset = 0;
		bool foundMoov = false;

		while (offset + 8 <= fileLength)
		{
			stream.Seek(offset, SeekOrigin.Begin);
			int read = stream.Read(header.Slice(0, 8));
			if (read < 8)
			{
				break;
			}

			uint size32 = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(0, 4));
			uint type = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(4, 4));

			if (offset == 0 && !IsKnownTopLevelBoxType(type))
			{
				return false;
			}

			long boxSize;
			int headerSize = 8;

			if (size32 == 1)
			{
				if (offset + 16 > fileLength)
				{
					break;
				}

				if (stream.Read(header.Slice(8, 8)) < 8)
				{
					break;
				}

				ulong size64 = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(8, 8));
				if (size64 < 16 || size64 > (ulong)(fileLength - offset))
				{
					break;
				}

				boxSize = (long)size64;
				headerSize = 16;
			}
			else if (size32 == 0)
			{
				boxSize = fileLength - offset;
			}
			else
			{
				if (size32 < 8 || offset + size32 > fileLength)
				{
					break;
				}

				boxSize = size32;
			}

			var box = new TopLevelBox(offset, boxSize, headerSize, type);
			boxes.Add(box);

			if (type == TypeMoov && !foundMoov)
			{
				moovBox = box;
				foundMoov = true;
			}

			offset += boxSize;
		}

		return foundMoov;
	}

	private static bool IsKnownTopLevelBoxType(uint type)
	{
		return type == TypeFtyp
			|| type == TypeMoov
			|| type == TypeMdat
			|| type == TypeFree
			|| type == TypeSkip
			|| type == TypeWide
			|| type == TypePnot
			|| type == TypeUuid
			|| type == TypeMoof
			|| type == TypeStyp;
	}

	private static List<MemoryBox> EnumerateMemoryBoxes(ReadOnlySpan<byte> buffer, int start, int end)
	{
		var boxes = new List<MemoryBox>();
		int pos = start;
		while (pos + 8 <= end)
		{
			if (!TryReadMemoryBoxHeader(buffer, pos, end, out MemoryBox box))
			{
				break;
			}

			boxes.Add(box);
			pos += box.Size;
		}

		return boxes;
	}

	private static bool TryReadMemoryBoxHeader(ReadOnlySpan<byte> buffer, int pos, int end, out MemoryBox box)
	{
		box = default;
		if (pos + 8 > end)
		{
			return false;
		}

		uint size32 = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(pos, 4));
		uint type = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(pos + 4, 4));

		long boxSize;
		int headerSize = 8;
		if (size32 == 1)
		{
			if (pos + 16 > end)
			{
				return false;
			}

			ulong size64 = BinaryPrimitives.ReadUInt64BigEndian(buffer.Slice(pos + 8, 8));
			if (size64 < 16 || size64 > (ulong)(end - pos))
			{
				return false;
			}

			boxSize = (long)size64;
			headerSize = 16;
		}
		else if (size32 == 0)
		{
			boxSize = end - pos;
		}
		else
		{
			if (size32 < 8 || pos + size32 > end)
			{
				return false;
			}

			boxSize = size32;
		}

		box = new MemoryBox(pos, (int)boxSize, headerSize, type);
		return true;
	}

	private static void CopyStreamRange(Stream source, Stream destination, long offset, long length)
	{
		if (length <= 0)
		{
			return;
		}

		source.Seek(offset, SeekOrigin.Begin);
		byte[] buffer = new byte[(int)Math.Min(StreamCopyBufferSize, length)];
		long remaining = length;
		while (remaining > 0)
		{
			int toRead = (int)Math.Min(buffer.Length, remaining);
			int read = source.Read(buffer, 0, toRead);
			if (read <= 0)
			{
				throw new EndOfStreamException("Unexpected end of file while copying ISOBMFF stream.");
			}

			destination.Write(buffer, 0, read);
			remaining -= read;
		}
	}

	private static void ReadExactly(Stream stream, byte[] buffer)
	{
		int offset = 0;
		while (offset < buffer.Length)
		{
			int read = stream.Read(buffer, offset, buffer.Length - offset);
			if (read <= 0)
			{
				throw new EndOfStreamException("Unexpected end of file while reading ISOBMFF box.");
			}

			offset += read;
		}
	}
}
