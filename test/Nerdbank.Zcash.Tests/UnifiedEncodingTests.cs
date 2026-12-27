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
}
