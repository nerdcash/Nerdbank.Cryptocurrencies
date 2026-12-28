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
}
