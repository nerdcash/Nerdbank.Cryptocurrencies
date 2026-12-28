// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

public class UnifiedEncodingTests
{
	[Test]
	public void F4Jumble_MaxLength_RoundTrips()
	{
		byte[] data = new byte[UnifiedEncoding.MaxF4JumbleInputLength];
		for (int i = 0; i < data.Length; i++)
		{
			data[i] = (byte)(i * 31);
		}

		byte[] original = (byte[])data.Clone();
		UnifiedEncoding.F4Jumble(data);
		Assert.NotEqual(original, data);

		UnifiedEncoding.F4Jumble(data, inverted: true);
		Assert.Equal(original, data);
	}

	[Test]
	public void TryDecode_RejectsOversizedTagBeforeAllocating()
	{
		string hostile = "tu" + new string('q', 256) + "1qqqqqq";
		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out _));
		Assert.Equal(DecodeError.UnrecognizedHRP, errorCode);
		Assert.True(ZcashAddress.TryDecode("tu1xutrwp58eyuhxztt0ek2vhlpna77cnrwuapna83lrhsmxcfrs58zzy89t2sk0c0d2t2est09d8neuh864u0adx2g", out _, out _, out _));
	}

	[Test]
	public void TryDecode_RejectsOversizedPayloadBeforeAllocating()
	{
		int dataChars = (((UnifiedEncoding.MaxF4JumbleInputLength + 1) * 8) / 5) + 6 + 8;
		string hostile = "tu1" + new string('q', dataChars);
		(int Tag, int Data)? decodedLength = Bech32.GetDecodedLength(hostile);
		Assert.NotNull(decodedLength);
		Assert.True(decodedLength.Value.Data > UnifiedEncoding.MaxF4JumbleInputLength);

		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.UnexpectedLength, errorCode);
		Assert.Equal(Strings.InvalidAddressLength, errorMessage);
		Assert.False(ZcashAddress.TryDecode(hostile, out _, out _, out _));
	}

	[Test]
	public void TryDecode_RejectsUndersizedPayloadBeforeAllocating()
	{
		string hostile = "tu1" + new string('q', 32);
		(int Tag, int Data)? decodedLength = Bech32.GetDecodedLength(hostile);
		Assert.NotNull(decodedLength);
		Assert.True(decodedLength.Value.Data < UnifiedEncoding.MinF4JumbleInputLength);

		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.UnexpectedLength, errorCode);
		Assert.Equal(Strings.InvalidAddressLength, errorMessage);
	}

	[Test]
	public void TryDecode_RejectsNonAsciiHrpThatExceedsPaddingBytes()
	{
		string hrp = "üüüüüüüüü";
		byte[] payload = new byte[UnifiedEncoding.MinF4JumbleInputLength];
		char[] encoded = new char[Bech32.GetEncodedLength(hrp.Length, payload.Length)];
		int written = Bech32.Bech32m.Encode(hrp, payload, encoded);
		string hostile = encoded.AsSpan(0, written).ToString();

		Assert.True(hrp.Length <= UnifiedEncoding.PaddingLength);
		Assert.True(System.Text.Encoding.UTF8.GetByteCount(hrp) > UnifiedEncoding.PaddingLength);
		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.UnrecognizedHRP, errorCode);
		Assert.Equal(Strings.UnrecognizedAddress, errorMessage);
		Assert.False(ZcashAddress.TryDecode(hostile, out _, out _, out _));
		Assert.False(UnifiedViewingKey.TryDecode(hostile, out _, out _, out _));
	}

	[Test]
	public void TryDecode_RejectsUppercaseHrpThatExceedsPaddingBytesAfterLowercasing()
	{
		string hrp = "ȺȺȺȺȺȺȺȺ";
		byte[] payload = new byte[UnifiedEncoding.MinF4JumbleInputLength];
		char[] encoded = new char[Bech32.GetEncodedLength(hrp.Length, payload.Length)];
		int written = Bech32.Bech32m.Encode(hrp, payload, encoded);
		string hostile = encoded.AsSpan(0, written).ToString().ToUpperInvariant();

		Assert.True(hrp.Length <= UnifiedEncoding.PaddingLength);
		Assert.Equal(UnifiedEncoding.PaddingLength, System.Text.Encoding.UTF8.GetByteCount(hrp));
		Assert.True(System.Text.Encoding.UTF8.GetByteCount(hrp.ToLowerInvariant()) > UnifiedEncoding.PaddingLength);
		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.UnrecognizedHRP, errorCode);
		Assert.Equal(Strings.UnrecognizedAddress, errorMessage);
		Assert.False(ZcashAddress.TryDecode(hostile, out _, out _, out _));
		Assert.False(UnifiedViewingKey.TryDecode(hostile, out _, out _, out _));
	}

	[Test]
	public void TryDecode_RejectsEncodingLongerThanMaximum()
	{
		int maxEncodingLength = Bech32.GetEncodedLength(UnifiedEncoding.PaddingLength, UnifiedEncoding.MaxF4JumbleInputLength);
		string hostile = "tu1" + new string('q', maxEncodingLength);
		Assert.True(hostile.Length > maxEncodingLength);

		Assert.False(UnifiedEncoding.TryDecode(hostile, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.UnexpectedLength, errorCode);
		Assert.Equal(Strings.InvalidAddressLength, errorMessage);
		Assert.False(ZcashAddress.TryDecode(hostile, out _, out _, out _));
	}

	[Test]
	public void TryDecode_RejectsDuplicateTypeCodes()
	{
		string address = EncodeRawItems(
			"tu",
			(0x03, new byte[43]),
			(0x03, new byte[43]));

		Assert.False(UnifiedEncoding.TryDecode(address, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.Other, errorCode);
		Assert.Equal(Strings.DuplicateUnifiedTypeCode, errorMessage);
		Assert.False(ZcashAddress.TryDecode(address, out _, out _, out _));

		string viewingKey = EncodeRawItems(
			"uview",
			(0x03, new byte[43]),
			(0x03, new byte[43]));
		Assert.False(UnifiedViewingKey.TryDecode(viewingKey, out DecodeError? viewingKeyError, out string? viewingKeyMessage, out _));
		Assert.Equal(DecodeError.Other, viewingKeyError);
		Assert.Equal(Strings.DuplicateUnifiedTypeCode, viewingKeyMessage);
	}

	[Test]
	public void TryDecode_RejectsOutOfOrderTypeCodes()
	{
		string address = EncodeRawItems(
			"tu",
			(0x03, new byte[43]),
			(0x02, new byte[43]));

		Assert.False(UnifiedEncoding.TryDecode(address, out _, out _, out DecodeError? errorCode, out string? errorMessage));
		Assert.Equal(DecodeError.Other, errorCode);
		Assert.Equal(Strings.UnifiedTypeCodesOutOfOrder, errorMessage);
		Assert.False(ZcashAddress.TryDecode(address, out _, out _, out _));

		string viewingKey = EncodeRawItems(
			"uview",
			(0x03, new byte[43]),
			(0x02, new byte[43]));
		Assert.False(UnifiedViewingKey.TryDecode(viewingKey, out DecodeError? viewingKeyError, out string? viewingKeyMessage, out _));
		Assert.Equal(DecodeError.Other, viewingKeyError);
		Assert.Equal(Strings.UnifiedTypeCodesOutOfOrder, viewingKeyMessage);
	}

	private static string EncodeRawItems(string humanReadablePart, params (uint TypeCode, byte[] Data)[] items)
	{
		int totalLength = UnifiedEncoding.PaddingLength;
		foreach ((uint typeCode, byte[] data) in items)
		{
			totalLength += CompactSize.GetEncodedLength(typeCode);
			totalLength += CompactSize.GetEncodedLength((ulong)data.Length);
			totalLength += data.Length;
		}

		byte[] unifiedBytes = new byte[totalLength];
		int bytesWritten = 0;
		foreach ((uint typeCode, byte[] data) in items)
		{
			bytesWritten += CompactSize.Encode(typeCode, unifiedBytes.AsSpan(bytesWritten));
			bytesWritten += CompactSize.Encode((ulong)data.Length, unifiedBytes.AsSpan(bytesWritten));
			data.CopyTo(unifiedBytes.AsSpan(bytesWritten));
			bytesWritten += data.Length;
		}

		bytesWritten += UnifiedEncoding.InitializePadding(humanReadablePart, unifiedBytes.AsSpan(bytesWritten, UnifiedEncoding.PaddingLength));
		UnifiedEncoding.F4Jumble(unifiedBytes.AsSpan(0, bytesWritten));

		char[] unifiedChars = new char[Bech32.GetEncodedLength(humanReadablePart.Length, unifiedBytes.Length)];
		int finalLength = Bech32.Bech32m.Encode(humanReadablePart, unifiedBytes, unifiedChars);
		return unifiedChars.AsSpan(0, finalLength).ToString();
	}
}
