// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Buffers;
using System.Text;

namespace Nerdbank.Zcash;

/// <summary>
/// Utility methods for unified address and viewing key encoding/decoding.
/// </summary>
internal static class UnifiedEncoding
{
	/// <summary>
	/// The length of the padding in a unified address.
	/// </summary>
	internal const int PaddingLength = 16;

	/// <summary>
	/// The shortest allowed length of the input to the <see cref="F4Jumble"/> function.
	/// </summary>
	internal const int MinF4JumbleInputLength = 38;

	/// <summary>
	/// The longest allowed length of the input to the <see cref="F4Jumble"/> function.
	/// </summary>
	internal const int MaxF4JumbleInputLength = 4194368;

	private const int F4OutputLength = 64; // known in the spec as ℒᵢ

	private static ReadOnlySpan<byte> StartingHPersonalization => new byte[] { 85, 65, 95, 70, 52, 74, 117, 109, 98, 108, 101, 95, 72, 0, 0, 0 };

	private static ReadOnlySpan<byte> StartingGPersonalization => new byte[] { 85, 65, 95, 70, 52, 74, 117, 109, 98, 108, 101, 95, 71, 0, 0, 0 };

	/// <summary>
	/// Creates a unified address or viewing key with the given set of elements.
	/// </summary>
	/// <param name="humanReadablePart">The human readable part for the string.</param>
	/// <param name="elements">The elements to include.</param>
	/// <param name="metadata">The metadata to encode.</param>
	/// <returns>The unified encoding.</returns>
	internal static string Encode(string humanReadablePart, IEnumerable<IUnifiedEncodingElement> elements, UnifiedEncodingMetadata metadata)
	{
		Requires.NotNull(elements);

		List<(uint TypeCode, ReadOnlyMemory<byte> Data)> items = new();
		foreach (IUnifiedEncodingElement element in elements.Concat(metadata.GetElements()))
		{
			byte[] buffer = new byte[element.UnifiedDataLength];
			int length = element.WriteUnifiedData(buffer);
			items.Add((element.UnifiedTypeCode, buffer.AsMemory(0, length)));
		}

		return EncodeItems(humanReadablePart, items);
	}

	/// <summary>
	/// Creates a unified address or viewing key from raw typecodes and payloads.
	/// </summary>
	/// <param name="humanReadablePart">The human readable part for the string.</param>
	/// <param name="items">The items to include. Typecodes are encoded as CompactSize values.</param>
	/// <returns>The unified encoding.</returns>
	internal static string EncodeItems(string humanReadablePart, IEnumerable<(uint TypeCode, ReadOnlyMemory<byte> Data)> items)
	{
		Requires.NotNull(humanReadablePart);
		Requires.NotNull(items);

		SortedDictionary<uint, ReadOnlyMemory<byte>> encodingByTypeCode = new();
		foreach ((uint typeCode, ReadOnlyMemory<byte> data) in items)
		{
			if (!encodingByTypeCode.TryAdd(typeCode, data))
			{
				throw new ArgumentException($"Only one element per type code is allowed, but two with typecode {typeCode} were included.", nameof(items));
			}
		}

		Requires.Argument(encodingByTypeCode.Count > 0, nameof(items), "At least one element is required, but the sequence was empty.");

		int totalLength = PaddingLength;
		foreach (KeyValuePair<uint, ReadOnlyMemory<byte>> item in encodingByTypeCode)
		{
			totalLength += CompactSize.GetEncodedLength(item.Key);
			totalLength += CompactSize.GetEncodedLength((ulong)item.Value.Length);
			totalLength += item.Value.Length;
		}

		byte[]? unifiedBytesSharedArray = null;
		try
		{
			unifiedBytesSharedArray = ArrayPool<byte>.Shared.Rent(totalLength);
			Span<byte> unifiedBytes = unifiedBytesSharedArray.AsSpan(0, totalLength);
			int bytesWritten = 0;
			foreach (KeyValuePair<uint, ReadOnlyMemory<byte>> item in encodingByTypeCode)
			{
				bytesWritten += CompactSize.Encode(item.Key, unifiedBytes[bytesWritten..]);
				bytesWritten += CompactSize.Encode((ulong)item.Value.Length, unifiedBytes[bytesWritten..]);
				bytesWritten += item.Value.Span.CopyToRetLength(unifiedBytes[bytesWritten..]);
			}

			bytesWritten += InitializePadding(humanReadablePart, unifiedBytes.Slice(bytesWritten, PaddingLength));
			Assumes.True(bytesWritten == totalLength);

			F4Jumble(unifiedBytes[..bytesWritten]);

			int unifiedCharsLength = Bech32.GetEncodedLength(humanReadablePart.Length, unifiedBytes.Length);
			char[]? unifiedCharsSharedArray = null;
			try
			{
				unifiedCharsSharedArray = ArrayPool<char>.Shared.Rent(unifiedCharsLength);
				Span<char> unifiedChars = unifiedCharsSharedArray.AsSpan(0, unifiedCharsLength);
				int finalLength = Bech32.Bech32m.Encode(humanReadablePart, unifiedBytes, unifiedChars);
				Assumes.True(unifiedChars.Length == finalLength);

				return unifiedChars.ToString();
			}
			finally
			{
				if (unifiedCharsSharedArray is not null)
				{
					ArrayPool<char>.Shared.Return(unifiedCharsSharedArray, clearArray: true);
				}
			}
		}
		finally
		{
			if (unifiedBytesSharedArray is not null)
			{
				ArrayPool<byte>.Shared.Return(unifiedBytesSharedArray, clearArray: true);
			}
		}
	}

	/// <summary>
	/// Decodes a unified string into its human readable part and various elements.
	/// </summary>
	/// <param name="encoding">The unified address or viewing key.</param>
	/// <param name="humanReadablePart">Receives the human readable part of the unified encoding, if successful.</param>
	/// <param name="elements">Receives the elements that were embedded in the unified encoding, if successful.</param>
	/// <param name="errorCode">Receives the error code, if unsuccessful.</param>
	/// <param name="errorMessage">Receives the error message, if unsuccessful.</param>
	/// <returns>A value indicating whether decoding was successful.</returns>
	internal static bool TryDecode(ReadOnlySpan<char> encoding, [NotNullWhen(true)] out string? humanReadablePart, [NotNullWhen(true)] out IReadOnlyList<UnknownElement>? elements, [NotNullWhen(false)] out DecodeError? errorCode, [NotNullWhen(false)] out string? errorMessage)
	{
		humanReadablePart = null;
		elements = null;

		// Reject encodings longer than any valid unified string before measuring or allocating.
		if (encoding.Length > Bech32.GetEncodedLength(PaddingLength, MaxF4JumbleInputLength))
		{
			errorCode = DecodeError.UnexpectedLength;
			errorMessage = Strings.InvalidAddressLength;
			return false;
		}

		(int Tag, int Data)? length = Bech32.GetDecodedLength(encoding);
		if (length is null)
		{
			errorCode = DecodeError.UnrecognizedAddressType;
			errorMessage = Strings.UnrecognizedAddress;
			return false;
		}

		// The unified encoding stores the HRP in a 16-byte padding field, so a longer tag cannot be valid.
		// Character count alone is not enough: a non-ASCII HRP can fit in 16 characters and still exceed 16 UTF-8 bytes.
		// Bech32 decoding lowercases the HRP before that padding is written, and some characters grow when lowercased.
		// Count the normalized form so those inputs are rejected here instead of throwing while writing the padding.
		if (length.Value.Tag > PaddingLength)
		{
			errorCode = DecodeError.UnrecognizedHRP;
			errorMessage = Strings.UnrecognizedAddress;
			return false;
		}

		Span<char> normalizedHrp = stackalloc char[length.Value.Tag];
		for (int i = 0; i < normalizedHrp.Length; i++)
		{
			normalizedHrp[i] = char.ToLowerInvariant(encoding[i]);
		}

		if (Encoding.UTF8.GetByteCount(normalizedHrp) > PaddingLength)
		{
			errorCode = DecodeError.UnrecognizedHRP;
			errorMessage = Strings.UnrecognizedAddress;
			return false;
		}

		// ZIP-316 bounds the F4Jumble payload. Reject lengths outside that range before
		// allocating the decoded buffer or the Bech32 work buffers.
		if (length.Value.Data is < MinF4JumbleInputLength or > MaxF4JumbleInputLength)
		{
			errorCode = DecodeError.UnexpectedLength;
			errorMessage = Strings.InvalidAddressLength;
			return false;
		}

		Span<char> humanReadablePartChars = stackalloc char[length.Value.Tag];
		Memory<byte> data = new byte[length.Value.Data];
		if (!Bech32.Bech32m.TryDecode(encoding, humanReadablePartChars, data.Span, out errorCode, out errorMessage, out _))
		{
			return false;
		}

		humanReadablePart = humanReadablePartChars.ToString();

		F4Jumble(data.Span, inverted: true);

		// Verify the 16-byte padding is as expected.
		Span<byte> padding = stackalloc byte[PaddingLength];
		InitializePadding(humanReadablePart, padding);
		if (!data.Span[^padding.Length..].SequenceEqual(padding))
		{
			errorCode = DecodeError.BadPadding;
			errorMessage = Strings.InvalidPadding;
			return false;
		}

		// Strip the padding.
		data = data[..^padding.Length];

		List<UnknownElement> elementsList = new();
		elements = elementsList;
		uint? previousTypeCode = null;
		while (data.Length > 0)
		{
			// ZIP-316 encodes both the typecode and the length as CompactSize.
			if (!TryReadCompactSize(data.Span, out ulong typeCodeUL, out int typeCodeLength) || typeCodeUL > 0x2000000)
			{
				errorCode = DecodeError.UnrecognizedAddressType;
				errorMessage = Strings.UnrecognizedAddress;
				return false;
			}

			uint typeCode = (uint)typeCodeUL;
			if (previousTypeCode is uint previous)
			{
				if (typeCode == previous)
				{
					errorCode = DecodeError.Other;
					errorMessage = Strings.DuplicateUnifiedTypeCode;
					return false;
				}

				if (typeCode < previous)
				{
					errorCode = DecodeError.Other;
					errorMessage = Strings.UnifiedTypeCodesOutOfOrder;
					return false;
				}
			}

			previousTypeCode = typeCode;
			data = data[typeCodeLength..];
			if (!TryReadCompactSize(data.Span, out ulong keyLengthUL, out int keyLengthSize) || keyLengthUL > 0x2000000)
			{
				errorCode = DecodeError.UnexpectedLength;
				errorMessage = Strings.InvalidAddressLength;
				return false;
			}

			data = data[keyLengthSize..];
			int elementLength = checked((int)keyLengthUL);

			// Process each receiver type we support, and quietly ignore any we don't.
			if (data.Length < elementLength)
			{
				errorCode = DecodeError.UnexpectedLength;
				errorMessage = $"Expected data length {elementLength} but remaining data had only {data.Length} bytes left.";
				return false;
			}

			elementsList.Add(new UnknownElement(typeCode, data[..elementLength]));

			// Move on to the next receiver.
			data = data[elementLength..];
		}

		errorCode = null;
		errorMessage = null;
		return true;
	}

	/// <summary>
	/// Applies the F4Jumble function to the specified buffer.
	/// </summary>
	/// <param name="ua">The buffer to mutate.</param>
	/// <param name="inverted"><see langword="true" /> to reverse the process.</param>
	/// <exception cref="ArgumentException">Thrown when the input buffer is shorter than <see cref="MinF4JumbleInputLength"/> or longer than <see cref="MaxF4JumbleInputLength"/>.</exception>
	/// <devremarks>
	/// <see href="https://docs.rs/f4jumble/latest/src/f4jumble/lib.rs.html#208">Some source for inspiration</see> while interpreting the spec.
	/// </devremarks>
	internal static void F4Jumble(Span<byte> ua, bool inverted = false)
	{
		if (ua.Length is < MinF4JumbleInputLength or > MaxF4JumbleInputLength)
		{
			throw new ArgumentException($"The UA F4Jumble length must fall within [{MinF4JumbleInputLength}, {MaxF4JumbleInputLength}] but was {ua.Length}.", nameof(ua));
		}

		byte leftLength = (byte)Math.Min(F4OutputLength, ua.Length / 2);
		int rightLength = ua.Length - leftLength;
		byte[] arrayBufferSharedArray = ArrayPool<byte>.Shared.Rent(ua.Length);
		try
		{
			Span<byte> arrayBuffer = arrayBufferSharedArray.AsSpan(0, ua.Length);
			ua.CopyTo(arrayBuffer);

			Span<byte> hash = stackalloc byte[F4OutputLength];

			if (inverted)
			{
				RoundH(1, hash, arrayBuffer);
				RoundG(1, hash, arrayBuffer);
				RoundH(0, hash, arrayBuffer);
				RoundG(0, hash, arrayBuffer);
			}
			else
			{
				RoundG(0, hash, arrayBuffer);
				RoundH(0, hash, arrayBuffer);
				RoundG(1, hash, arrayBuffer);
				RoundH(1, hash, arrayBuffer);
			}

			arrayBuffer.CopyTo(ua);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(arrayBufferSharedArray, clearArray: true);
		}

		void RoundG(byte i, Span<byte> hash, Span<byte> arrayBuffer)
		{
			Span<byte> personalization = stackalloc byte[StartingGPersonalization.Length];
			StartingGPersonalization.CopyTo(personalization);
			personalization[^3] = i;
			int top = CeilDiv(rightLength, F4OutputLength);
			for (int j = 0; j < top; j++)
			{
				personalization[^2] = (byte)(j & 0xff);
				personalization[^1] = (byte)(j >> 8);
				Blake2B.Config config = new()
				{
					OutputSizeInBytes = F4OutputLength,
					Personalization = personalization,
				};
				int length = Blake2B.ComputeHash(arrayBuffer[..leftLength], hash, config);
				Xor(arrayBuffer[(leftLength + (j * F4OutputLength))..], hash[..length]);
			}
		}

		void RoundH(byte i, Span<byte> hash, Span<byte> arrayBuffer)
		{
			Span<byte> personalization = stackalloc byte[StartingHPersonalization.Length];
			StartingHPersonalization.CopyTo(personalization);
			personalization[^3] = i;
			Blake2B.Config config = new()
			{
				OutputSizeInBytes = leftLength,
				Personalization = personalization,
			};
			int length = Blake2B.ComputeHash(arrayBuffer.Slice(leftLength, rightLength), hash, config);
			Xor(arrayBuffer[..leftLength], hash[..length]);
		}

		static int CeilDiv(int number, int divisor) => (number + divisor - 1) / divisor;

		static void Xor(Span<byte> left, ReadOnlySpan<byte> right)
		{
			for (int i = 0; (i < left.Length) & (i < right.Length); i++)
			{
				left[i] ^= right[i];
			}
		}
	}

	/// <summary>
	/// Initializes the padding buffer.
	/// </summary>
	/// <param name="humanReadablePart">The human readable part for the encoding.</param>
	/// <param name="padding">The buffer to write to. It must be at least 16 bytes.</param>
	/// <returns>The number of bytes written to <paramref name="padding"/>. Always 16.</returns>
	internal static int InitializePadding(ReadOnlySpan<char> humanReadablePart, Span<byte> padding)
	{
		int written = Encoding.UTF8.GetBytes(humanReadablePart, padding[0..PaddingLength]);
		padding[written..PaddingLength].Clear();
		return PaddingLength;
	}

	/// <summary>
	/// Reads a CompactSize value when the buffer is long enough to contain it.
	/// </summary>
	/// <param name="buffer">The buffer to decode from.</param>
	/// <param name="value">Receives the decoded integer.</param>
	/// <param name="bytesRead">Receives the number of bytes consumed.</param>
	/// <returns><see langword="true" /> if a complete CompactSize value was read.</returns>
	private static bool TryReadCompactSize(ReadOnlySpan<byte> buffer, out ulong value, out int bytesRead)
	{
		value = 0;
		bytesRead = 0;
		if (buffer.IsEmpty)
		{
			return false;
		}

		int needed = buffer[0] switch
		{
			< 0xfd => 1,
			0xfd => 3,
			0xfe => 5,
			_ => 9,
		};
		if (buffer.Length < needed)
		{
			return false;
		}

		bytesRead = CompactSize.Decode(buffer, out value);
		return bytesRead == CompactSize.GetEncodedLength(value);
	}

	/// <summary>
	/// Represents an element read from a unified encoding.
	/// </summary>
	internal class UnknownElement : IUnifiedEncodingElement
	{
		/// <summary>
		/// Initializes a new instance of the <see cref="UnknownElement"/> class.
		/// </summary>
		/// <param name="typeCode">The type code.</param>
		/// <param name="content">The content of the element.</param>
		internal UnknownElement(uint typeCode, ReadOnlyMemory<byte> content)
		{
			this.UnifiedTypeCode = typeCode;
			this.Content = content;
		}

		/// <summary>
		/// Gets the CompactSize typecode of this element.
		/// </summary>
		public uint UnifiedTypeCode { get; }

		/// <inheritdoc/>
		byte IUnifiedEncodingElement.UnifiedTypeCode => checked((byte)this.UnifiedTypeCode);

		/// <inheritdoc/>
		public int UnifiedDataLength => this.Content.Length;

		/// <summary>
		/// Gets the content of the unknown element.
		/// </summary>
		public ReadOnlyMemory<byte> Content { get; }

		/// <inheritdoc/>
		public int WriteUnifiedData(Span<byte> destination) => this.Content.Span.CopyToRetLength(destination);
	}
}
