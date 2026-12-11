using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VidCoderCommon.Utilities;

/// <summary>
/// Reads container-level Matroska/WebM (<c>Tags</c>) UTF-8 comment metadata (<c>COMMENT</c>, <c>SUMMARY</c>, <c>DESCRIPTION</c>)
/// without scanning media <c>Cluster</c> payloads.
/// </summary>
public static class MatroskaCommentMetadata
{
	private const uint IdEbml = 0x1A45DFA3;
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

	private const int MaxMetadataElementBytes = 16 * 1024 * 1024;
	private const int MaxSeekHeadCount = 16;
	private const ulong GlobalTargetTypeValue = 50UL;

	private readonly record struct MemoryElement(uint Id, int DataOffset, int DataLength, int EndOffset);

	/// <summary>
	/// Returns true if <paramref name="stream"/> begins with the EBML header element ID (<c>0x1A45DFA3</c>).
	/// </summary>
	public static bool IsMatroskaStream(Stream stream)
	{
		if (stream == null || !stream.CanSeek || stream.Length < 4)
		{
			return false;
		}

		Span<byte> magic = stackalloc byte[4];
		stream.Seek(0, SeekOrigin.Begin);
		if (stream.Read(magic) < 4)
		{
			return false;
		}

		return magic[0] == 0x1A && magic[1] == 0x45 && magic[2] == 0xDF && magic[3] == 0xA3;
	}

	/// <summary>
	/// Reads container-level <c>COMMENT</c> (falling back to <c>SUMMARY</c>) and <c>DESCRIPTION</c>
	/// UTF-8 payloads from an EBML/Matroska/WebM stream.
	/// </summary>
	public static IsobmffCommentMetadata.CommentMetadata ReadCommentMetadata(Stream stream)
	{
		if (stream == null || !stream.CanSeek || stream.Length < 8)
		{
			return null;
		}

		stream.Seek(0, SeekOrigin.Begin);
		if (!TryReadStreamElementHeader(stream, stream.Length, out uint ebmlId, out long ebmlDataStart, out ulong ebmlSize, out bool ebmlUnknown)
			|| ebmlId != IdEbml
			|| ebmlUnknown
			|| ebmlSize > (ulong)(stream.Length - ebmlDataStart))
		{
			return null;
		}

		long segmentSearchOffset = ebmlDataStart + (long)ebmlSize;
		if (!TryFindSegment(stream, segmentSearchOffset, out long segmentDataStart, out long segmentEnd))
		{
			return null;
		}

		var visitedSeekHeads = new HashSet<long>();
		var pendingSeekHeads = new Queue<long>();
		var tagsOffsets = new SortedSet<long>();
		var cuesOffsets = new HashSet<long>();
		long firstClusterEnd = -1;

		// Phase A: Scan top-level Segment children before the first Cluster.
		long pos = segmentDataStart;
		while (pos < segmentEnd)
		{
			stream.Seek(pos, SeekOrigin.Begin);
			if (!TryReadStreamElementHeader(stream, segmentEnd, out uint elemId, out long dataStart, out ulong elemSize, out bool isUnknownSize))
			{
				break;
			}

			if (elemId == IdCluster)
			{
				if (!isUnknownSize && elemSize <= (ulong)(segmentEnd - dataStart))
				{
					firstClusterEnd = dataStart + (long)elemSize;
				}

				break;
			}

			if (isUnknownSize || elemSize > (ulong)(segmentEnd - dataStart))
			{
				break;
			}

			long elemEnd = dataStart + (long)elemSize;
			if (elemId == IdSeekHead)
			{
				if (visitedSeekHeads.Add(pos))
				{
					ParseSeekHeadFromStream(stream, dataStart, elemSize, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
				}
			}
			else if (elemId == IdTags)
			{
				tagsOffsets.Add(pos);
			}
			else if (elemId == IdCues)
			{
				cuesOffsets.Add(pos);
			}

			pos = elemEnd;
		}

		// Phase B: Follow chained SeekHead entries (e.g. secondary SeekHead at EOF).
		DrainPendingSeekHeads(stream, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);

		// Phase C: O(1) scan immediately after Cues for appended EOF Tags without a Seek(Tags) entry.
		var scannedCues = new HashSet<long>();
		while (scannedCues.Count < cuesOffsets.Count)
		{
			var cuesToScan = new List<long>();
			foreach (long cuesOffset in cuesOffsets)
			{
				if (scannedCues.Add(cuesOffset))
				{
					cuesToScan.Add(cuesOffset);
				}
			}

			foreach (long cuesOffset in cuesToScan)
			{
				stream.Seek(cuesOffset, SeekOrigin.Begin);
				if (!TryReadStreamElementHeader(stream, segmentEnd, out uint cuesId, out long cuesDataStart, out ulong cuesSize, out bool cuesUnknown)
					|| cuesId != IdCues
					|| cuesUnknown
					|| cuesSize > (ulong)(segmentEnd - cuesDataStart))
				{
					continue;
				}

				long afterCues = cuesDataStart + (long)cuesSize;
				ScanRangeForMetadataElements(stream, afterCues, segmentEnd, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
				DrainPendingSeekHeads(stream, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
			}
		}

		// Phase D: Fallback for unindexed MKVs lacking both Seek(Tags) and Cues (seeking past known-size Clusters).
		if (cuesOffsets.Count == 0 && tagsOffsets.Count == 0 && firstClusterEnd > 0)
		{
			ScanRangeForMetadataElements(stream, firstClusterEnd, segmentEnd, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
			DrainPendingSeekHeads(stream, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
		}

		if (tagsOffsets.Count == 0)
		{
			return null;
		}

		// Phase E: Parse Tags elements in ascending file-offset order so appended EOF Tags supersede earlier ones.
		byte[] commentUtf8 = null;
		byte[] summaryUtf8 = null;
		byte[] descriptionUtf8 = null;

		foreach (long tagsOffset in tagsOffsets)
		{
			stream.Seek(tagsOffset, SeekOrigin.Begin);
			if (!TryReadStreamElementHeader(stream, segmentEnd, out uint tagsId, out long tagsDataStart, out ulong tagsSize, out bool tagsUnknown)
				|| tagsId != IdTags
				|| tagsUnknown
				|| tagsSize == 0
				|| tagsSize > MaxMetadataElementBytes
				|| tagsSize > (ulong)(segmentEnd - tagsDataStart))
			{
				continue;
			}

			byte[] tagsBytes = new byte[(int)tagsSize];
			stream.Seek(tagsDataStart, SeekOrigin.Begin);
			if (!TryReadExactly(stream, tagsBytes))
			{
				continue;
			}

			ParseTagsPayload(tagsBytes, ref commentUtf8, ref summaryUtf8, ref descriptionUtf8);
		}

		byte[] resolvedComment = commentUtf8 ?? summaryUtf8;
		if (resolvedComment == null && descriptionUtf8 == null)
		{
			return null;
		}

		return new IsobmffCommentMetadata.CommentMetadata(resolvedComment, descriptionUtf8);
	}

	private static bool TryFindSegment(Stream stream, long offset, out long segmentDataStart, out long segmentEnd)
	{
		segmentDataStart = 0;
		segmentEnd = 0;

		long fileLength = stream.Length;
		while (offset < fileLength)
		{
			stream.Seek(offset, SeekOrigin.Begin);
			if (!TryReadStreamElementHeader(stream, fileLength, out uint elemId, out long dataStart, out ulong elemSize, out bool isUnknownSize))
			{
				return false;
			}

			if (elemId == IdSegment)
			{
				segmentDataStart = dataStart;
				segmentEnd = isUnknownSize || elemSize > (ulong)(fileLength - dataStart)
					? fileLength
					: dataStart + (long)elemSize;
				return true;
			}

			if (isUnknownSize || elemSize > (ulong)(fileLength - dataStart))
			{
				return false;
			}

			offset = dataStart + (long)elemSize;
		}

		return false;
	}

	private static void ScanRangeForMetadataElements(
		Stream stream,
		long startOffset,
		long endOffset,
		long segmentDataStart,
		long segmentEnd,
		HashSet<long> visitedSeekHeads,
		Queue<long> pendingSeekHeads,
		SortedSet<long> tagsOffsets,
		HashSet<long> cuesOffsets)
	{
		long pos = startOffset;
		while (pos < endOffset)
		{
			stream.Seek(pos, SeekOrigin.Begin);
			if (!TryReadStreamElementHeader(stream, endOffset, out uint elemId, out long dataStart, out ulong elemSize, out bool isUnknownSize))
			{
				break;
			}

			if (isUnknownSize || elemSize > (ulong)(endOffset - dataStart))
			{
				break;
			}

			long elemEnd = dataStart + (long)elemSize;
			if (elemId == IdTags)
			{
				tagsOffsets.Add(pos);
			}
			else if (elemId == IdCues)
			{
				cuesOffsets.Add(pos);
			}
			else if (elemId == IdSeekHead && visitedSeekHeads.Add(pos))
			{
				ParseSeekHeadFromStream(stream, dataStart, elemSize, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
			}

			pos = elemEnd;
		}
	}

	private static void DrainPendingSeekHeads(
		Stream stream,
		long segmentDataStart,
		long segmentEnd,
		HashSet<long> visitedSeekHeads,
		Queue<long> pendingSeekHeads,
		SortedSet<long> tagsOffsets,
		HashSet<long> cuesOffsets)
	{
		while (pendingSeekHeads.Count > 0 && visitedSeekHeads.Count <= MaxSeekHeadCount)
		{
			long seekHeadOffset = pendingSeekHeads.Dequeue();
			stream.Seek(seekHeadOffset, SeekOrigin.Begin);
			if (!TryReadStreamElementHeader(stream, segmentEnd, out uint elemId, out long dataStart, out ulong elemSize, out bool isUnknownSize)
				|| elemId != IdSeekHead
				|| isUnknownSize
				|| elemSize > MaxMetadataElementBytes
				|| elemSize > (ulong)(segmentEnd - dataStart))
			{
				continue;
			}

			ParseSeekHeadFromStream(stream, dataStart, elemSize, segmentDataStart, segmentEnd, visitedSeekHeads, pendingSeekHeads, tagsOffsets, cuesOffsets);
		}
	}

	private static void ParseSeekHeadFromStream(
		Stream stream,
		long dataStart,
		ulong elemSize,
		long segmentDataStart,
		long segmentEnd,
		HashSet<long> visitedSeekHeads,
		Queue<long> pendingSeekHeads,
		SortedSet<long> tagsOffsets,
		HashSet<long> cuesOffsets)
	{
		if (elemSize == 0 || elemSize > MaxMetadataElementBytes || elemSize > (ulong)(segmentEnd - dataStart))
		{
			return;
		}

		byte[] seekHeadBytes = new byte[(int)elemSize];
		stream.Seek(dataStart, SeekOrigin.Begin);
		if (!TryReadExactly(stream, seekHeadBytes))
		{
			return;
		}

		ReadOnlySpan<byte> span = seekHeadBytes;
		foreach (MemoryElement child in EnumerateMemoryElements(span, 0, span.Length))
		{
			if (child.Id != IdSeek)
			{
				continue;
			}

			uint? seekId = null;
			ulong? seekPosition = null;
			foreach (MemoryElement seekChild in EnumerateMemoryElements(span, child.DataOffset, child.EndOffset))
			{
				ReadOnlySpan<byte> payload = span.Slice(seekChild.DataOffset, seekChild.DataLength);
				if (seekChild.Id == IdSeekId && payload.Length >= 1 && payload.Length <= 4)
				{
					seekId = (uint)ReadBigEndianUInt(payload);
				}
				else if (seekChild.Id == IdSeekPosition && payload.Length <= 8)
				{
					seekPosition = ReadBigEndianUInt(payload);
				}
			}

			if (!seekId.HasValue || !seekPosition.HasValue || seekPosition.Value > (ulong)(segmentEnd - segmentDataStart))
			{
				continue;
			}

			long targetOffset = segmentDataStart + (long)seekPosition.Value;
			if (seekId.Value == IdTags)
			{
				tagsOffsets.Add(targetOffset);
			}
			else if (seekId.Value == IdCues)
			{
				cuesOffsets.Add(targetOffset);
			}
			else if (seekId.Value == IdSeekHead && visitedSeekHeads.Count < MaxSeekHeadCount && visitedSeekHeads.Add(targetOffset))
			{
				pendingSeekHeads.Enqueue(targetOffset);
			}
		}
	}

	private static void ParseTagsPayload(
		ReadOnlySpan<byte> tagsBytes,
		ref byte[] commentUtf8,
		ref byte[] summaryUtf8,
		ref byte[] descriptionUtf8)
	{
		foreach (MemoryElement tagElem in EnumerateMemoryElements(tagsBytes, 0, tagsBytes.Length))
		{
			if (tagElem.Id != IdTag)
			{
				continue;
			}

			if (!IsGlobalContainerTag(tagsBytes, tagElem))
			{
				continue;
			}

			foreach (MemoryElement simpleTag in EnumerateMemoryElements(tagsBytes, tagElem.DataOffset, tagElem.EndOffset))
			{
				if (simpleTag.Id != IdSimpleTag)
				{
					continue;
				}

				string tagName = null;
				byte[] tagValue = null;

				foreach (MemoryElement field in EnumerateMemoryElements(tagsBytes, simpleTag.DataOffset, simpleTag.EndOffset))
				{
					if (field.Id == IdTagName)
					{
						ReadOnlySpan<byte> nameSpan = TrimTrailingNul(tagsBytes.Slice(field.DataOffset, field.DataLength));
						tagName = Encoding.UTF8.GetString(nameSpan);
					}
					else if (field.Id == IdTagString)
					{
						ReadOnlySpan<byte> valueSpan = TrimTrailingNul(tagsBytes.Slice(field.DataOffset, field.DataLength));
						if (valueSpan.Length > 0)
						{
							tagValue = valueSpan.ToArray();
						}
					}
				}

				if (string.IsNullOrEmpty(tagName) || tagValue == null || tagValue.Length == 0)
				{
					continue;
				}

				if (tagName.Equals("COMMENT", StringComparison.OrdinalIgnoreCase))
				{
					commentUtf8 = tagValue;
				}
				else if (tagName.Equals("SUMMARY", StringComparison.OrdinalIgnoreCase))
				{
					summaryUtf8 = tagValue;
				}
				else if (tagName.Equals("DESCRIPTION", StringComparison.OrdinalIgnoreCase))
				{
					descriptionUtf8 = tagValue;
				}
			}
		}
	}

	private static bool IsGlobalContainerTag(ReadOnlySpan<byte> buffer, MemoryElement tagElem)
	{
		foreach (MemoryElement child in EnumerateMemoryElements(buffer, tagElem.DataOffset, tagElem.EndOffset))
		{
			if (child.Id != IdTargets)
			{
				continue;
			}

			if (child.DataLength == 0)
			{
				return true;
			}

			foreach (MemoryElement targetField in EnumerateMemoryElements(buffer, child.DataOffset, child.EndOffset))
			{
				ReadOnlySpan<byte> payload = buffer.Slice(targetField.DataOffset, targetField.DataLength);
				if (payload.Length > 8)
				{
					continue;
				}

				if (targetField.Id == IdTagTrackUid
					|| targetField.Id == IdTagEditionUid
					|| targetField.Id == IdTagChapterUid
					|| targetField.Id == IdTagAttachmentUid)
				{
					if (ReadBigEndianUInt(payload) != 0)
					{
						return false;
					}
				}
				else if (targetField.Id == IdTargetTypeValue)
				{
					if (ReadBigEndianUInt(payload) != GlobalTargetTypeValue)
					{
						return false;
					}
				}
			}
		}

		return true;
	}

	private static ReadOnlySpan<byte> TrimTrailingNul(ReadOnlySpan<byte> span)
	{
		int end = span.Length;
		while (end > 0 && span[end - 1] == 0)
		{
			end--;
		}

		return span.Slice(0, end);
	}

	private static List<MemoryElement> EnumerateMemoryElements(ReadOnlySpan<byte> buffer, int start, int end)
	{
		var elements = new List<MemoryElement>();
		int pos = start;
		while (pos < end)
		{
			if (!TryReadMemoryElementId(buffer, ref pos, end, out uint id))
			{
				break;
			}

			if (!TryReadMemoryDataSize(buffer, ref pos, end, out ulong size, out bool isUnknownSize))
			{
				break;
			}

			int elemEnd = isUnknownSize || size > (ulong)(end - pos)
				? end
				: pos + (int)size;
			elements.Add(new MemoryElement(id, pos, elemEnd - pos, elemEnd));
			pos = elemEnd;
		}

		return elements;
	}

	private static bool TryReadStreamElementHeader(
		Stream stream,
		long limit,
		out uint id,
		out long dataStart,
		out ulong dataSize,
		out bool isUnknownSize)
	{
		id = 0;
		dataStart = 0;
		dataSize = 0;
		isUnknownSize = false;

		if (!TryReadStreamElementId(stream, limit, out id))
		{
			return false;
		}

		if (!TryReadStreamDataSize(stream, limit, out dataSize, out isUnknownSize))
		{
			return false;
		}

		dataStart = stream.Position;
		return dataStart <= limit;
	}

	private static bool TryReadStreamElementId(Stream stream, long limit, out uint id)
	{
		id = 0;
		if (stream.Position >= limit)
		{
			return false;
		}

		int first = stream.ReadByte();
		if (first <= 0)
		{
			return false;
		}

		int length = GetVintLength((byte)first);
		if (length < 1 || length > 4 || stream.Position + (length - 1) > limit)
		{
			return false;
		}

		uint value = (uint)first;
		for (int i = 1; i < length; i++)
		{
			int next = stream.ReadByte();
			if (next < 0)
			{
				return false;
			}

			value = (value << 8) | (uint)next;
		}

		id = value;
		return true;
	}

	private static bool TryReadStreamDataSize(Stream stream, long limit, out ulong size, out bool isUnknownSize)
	{
		size = 0;
		isUnknownSize = false;
		if (stream.Position >= limit)
		{
			return false;
		}

		int first = stream.ReadByte();
		if (first <= 0)
		{
			return false;
		}

		int length = GetVintLength((byte)first);
		if (length < 1 || length > 8 || stream.Position + (length - 1) > limit)
		{
			return false;
		}

		int mask = 1 << (8 - length);
		ulong value = (ulong)(first & (mask - 1));
		for (int i = 1; i < length; i++)
		{
			int next = stream.ReadByte();
			if (next < 0)
			{
				return false;
			}

			value = (value << 8) | (uint)next;
		}

		ulong unknownSentinel = (1UL << (7 * length)) - 1UL;
		isUnknownSize = value == unknownSentinel;
		size = value;
		return true;
	}

	private static bool TryReadMemoryElementId(ReadOnlySpan<byte> buffer, ref int pos, int end, out uint id)
	{
		id = 0;
		if (pos >= end)
		{
			return false;
		}

		byte first = buffer[pos];
		if (first == 0)
		{
			return false;
		}

		int length = GetVintLength(first);
		if (length < 1 || length > 4 || pos + length > end)
		{
			return false;
		}

		uint value = first;
		for (int i = 1; i < length; i++)
		{
			value = (value << 8) | buffer[pos + i];
		}

		pos += length;
		id = value;
		return true;
	}

	private static bool TryReadMemoryDataSize(ReadOnlySpan<byte> buffer, ref int pos, int end, out ulong size, out bool isUnknownSize)
	{
		size = 0;
		isUnknownSize = false;
		if (pos >= end)
		{
			return false;
		}

		byte first = buffer[pos];
		if (first == 0)
		{
			return false;
		}

		int length = GetVintLength(first);
		if (length < 1 || length > 8 || pos + length > end)
		{
			return false;
		}

		int mask = 1 << (8 - length);
		ulong value = (ulong)(first & (mask - 1));
		for (int i = 1; i < length; i++)
		{
			value = (value << 8) | buffer[pos + i];
		}

		pos += length;
		ulong unknownSentinel = (1UL << (7 * length)) - 1UL;
		isUnknownSize = value == unknownSentinel;
		size = value;
		return true;
	}

	private static int GetVintLength(byte firstByte)
	{
		int mask = 0x80;
		for (int length = 1; length <= 8; length++)
		{
			if ((firstByte & mask) != 0)
			{
				return length;
			}

			mask >>= 1;
		}

		return 0;
	}

	private static ulong ReadBigEndianUInt(ReadOnlySpan<byte> bytes)
	{
		ulong value = 0;
		for (int i = 0; i < bytes.Length; i++)
		{
			value = (value << 8) | bytes[i];
		}

		return value;
	}

	private static bool TryReadExactly(Stream stream, byte[] buffer)
	{
		int offset = 0;
		while (offset < buffer.Length)
		{
			int read = stream.Read(buffer, offset, buffer.Length - offset);
			if (read <= 0)
			{
				return false;
			}

			offset += read;
		}

		return true;
	}
}
