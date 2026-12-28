// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

public class UnifiedEncodingMetadataTests
{
	[Test]
	public void ExpirationDate_TruncatesToSecondPrecision()
	{
		DateTimeOffset secondPrecision = new(1971, 2, 3, 4, 5, 6, TimeSpan.Zero);
		DateTimeOffset msPrecision = secondPrecision.AddMilliseconds(5);
		UnifiedEncodingMetadata metadata = new()
		{
			ExpirationDate = msPrecision,
		};
		Assert.Equal(secondPrecision, metadata.ExpirationDate);
		Assert.Equal((ulong)secondPrecision.ToUnixTimeSeconds(), metadata.ExpirationTimeSeconds);
	}

	[Test]
	[Arguments(253402300799UL)]
	[Arguments(253402300800UL)]
	[Arguments(ulong.MaxValue)]
	public void ExpirationTimeSeconds_PreservesFullUnsignedRange(ulong seconds)
	{
		UnifiedEncodingMetadata metadata = new() { ExpirationTimeSeconds = seconds };
		Assert.Equal(seconds, metadata.ExpirationTimeSeconds);
		if (seconds <= 253402300799UL)
		{
			Assert.Equal(DateTimeOffset.FromUnixTimeSeconds((long)seconds), metadata.ExpirationDate);
		}
		else
		{
			Assert.Null(metadata.ExpirationDate);
		}
	}

	[Test]
	public void Equality()
	{
		UnifiedEncodingMetadata metadata1a = new()
		{
			ExpirationDate = new(2021, 2, 3, 4, 5, 6, TimeSpan.Zero),
			ExpirationHeight = 123,
		};
		UnifiedEncodingMetadata metadata1b = new()
		{
			ExpirationDate = new(2021, 2, 3, 4, 5, 6, TimeSpan.Zero),
			ExpirationHeight = 123,
		};

		UnifiedEncodingMetadata metadata2 = new()
		{
			ExpirationDate = new(2022, 2, 3, 4, 5, 6, TimeSpan.Zero),
			ExpirationHeight = 123,
		};
		UnifiedEncodingMetadata metadata3 = new()
		{
			ExpirationDate = new(2021, 2, 3, 4, 5, 6, TimeSpan.Zero),
			ExpirationHeight = 124,
		};

		Assert.Equal(metadata1a, metadata1b);
		Assert.NotEqual(metadata1a, metadata2);
		Assert.NotEqual(metadata1a, metadata3);
	}
}
