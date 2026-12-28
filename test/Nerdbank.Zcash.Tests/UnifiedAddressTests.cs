// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

public class UnifiedAddressTests : TestBase
{
	private readonly ITestOutputHelper logger;

	public UnifiedAddressTests()
	{
		this.logger = TestOutputHelper.Instance;
	}

	public static object?[][] InvalidAddresses => new object?[][]
	{
		new object?[] { "u1" },
		new object?[] { "u1oecuh" },
	};

	[Test]
	public void Receivers_UnifiedMultiple()
	{
		UnifiedAddress addr = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(ValidUnifiedAddressOrchardSapling));
		Assert.Equal(
			new[]
			{
				ZcashAddress.Decode(ValidUnifiedAddressOrchard),
				ZcashAddress.Decode(ValidSaplingAddress),
			},
			addr.Receivers);

		addr = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(ValidUnifiedAddressOrchardSaplingTransparentP2PKH));
		Assert.Equal(
			new[]
			{
				ZcashAddress.Decode(ValidUnifiedAddressOrchard),
				ZcashAddress.Decode(ValidSaplingAddress),
				ZcashAddress.Decode(ValidTransparentP2PKHAddress),
			},
			addr.Receivers);

		addr = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(ValidUnifiedAddressOrchardSaplingTransparentP2SH));
		Assert.Equal(
			new[]
			{
				ZcashAddress.Decode(ValidUnifiedAddressOrchard),
				ZcashAddress.Decode(ValidSaplingAddress),
				ZcashAddress.Decode(ValidTransparentP2SHAddress),
			},
			addr.Receivers);
	}

	[Test]
	public void GetPoolReceiver()
	{
		var ua = (UnifiedAddress)ZcashAddress.Decode(ValidUnifiedAddressOrchardSaplingTransparentP2PKH);
		OrchardReceiver orchard = ua.GetPoolReceiver<OrchardReceiver>() ?? throw new Exception("Missing Orchard receiver");
		SaplingReceiver sapling = ua.GetPoolReceiver<SaplingReceiver>() ?? throw new Exception("Missing Sapling receiver");
		TransparentP2PKHReceiver p2pkh = ua.GetPoolReceiver<TransparentP2PKHReceiver>() ?? throw new Exception("Missing P2PKH receiver");
		Assert.Null(ua.GetPoolReceiver<TransparentP2SHReceiver>());
	}

	[Test]
	public void HasShieldedReceiver()
	{
		Assert.True(ZcashAddress.Decode(ValidUnifiedAddressOrchardSaplingTransparentP2PKH).HasShieldedReceiver);
		Assert.True(ZcashAddress.Decode(ValidUnifiedAddressSapling).HasShieldedReceiver);
	}

	[Test]
	public void Create_RejectsEmptyInputs()
	{
		Assert.Throws<ArgumentNullException>(() => UnifiedAddress.Create(null!));
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(Array.Empty<ZcashAddress>()));
	}

	[Test]
	public void Create_RejectsAddressWithUnrecognizedReceiver()
	{
		ZcashAddress withUnknownReceiver = ZcashAddress.Decode("tu1ht2yjds26tv207g7cc97yyc5xjcvtgvgv50d9x4cxep3tyc0qrpmq2um2n3m6s9alkwrk5ye2xntv4cjjea5t9jfl3fd7rsxglj8panmntj2alpph5ctlk2fuhqlx9un4lyzp5z988yrwg");
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(withUnknownReceiver, ZcashAddress.Decode(ValidUnifiedAddressSapling)));
	}

	[Test]
	public void Decode_AcceptsUnknownOnlyRevision2Address()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu1m62k3rtl3q9rlffx7zcyawcsuggz5updyxfv7qjd0phn9tp97erx2zfw2dnup7zx2fh04uyqtsths09jrnxvrt"));
		Assert.Equal(2, ua.Revision);
		Assert.Equal(ZcashNetwork.MainNet, ua.Network);
		Assert.Empty(ua.Receivers);
		Assert.False(ua.HasShieldedReceiver);
	}

	[Test]
	public void Decode_AcceptsRevision0TransparentPlusUnknownReceiver()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("u1v6e3n26893s4uergtj7ucwd2z902tladn6zngdfdmuj940g6wnv4y0m074x3w5ts5d46xgwyhtt86092xz5y3rnhfnyuwcvvd24tz8ufgr0ad8y68wwqcd3rat"));
		Assert.Equal(0, ua.Revision);
		Assert.Equal(ZcashNetwork.MainNet, ua.Network);
		Assert.Single(ua.Receivers);
		Assert.Equal(ZcashAddress.Decode(ValidTransparentP2PKHAddress).GetPoolReceiver<TransparentP2PKHReceiver>(), ua.GetPoolReceiver<TransparentP2PKHReceiver>());
		Assert.False(ZcashAddress.TryDecode("u1ptp97njjg73gu6ku7g0shltpq87695mz624hryhw6nzwt6cess4sjvy2qv9acl5sz7d", out _, out _, out _));
	}

	[Test]
	public void WithMetadata_PromotesRevision0UnknownReceiverAddress()
	{
		UnifiedAddress withUnknownReceiver = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("u1v6e3n26893s4uergtj7ucwd2z902tladn6zngdfdmuj940g6wnv4y0m074x3w5ts5d46xgwyhtt86092xz5y3rnhfnyuwcvvd24tz8ufgr0ad8y68wwqcd3rat"));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = withUnknownReceiver.WithMetadata(metadata);

		Assert.Equal(0, withUnknownReceiver.Revision);
		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tu1", updated.Address);
		Assert.Equal(withUnknownReceiver.GetPoolReceiver<TransparentP2PKHReceiver>(), updated.GetPoolReceiver<TransparentP2PKHReceiver>());
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, withUnknownReceiver.IsMatch(updated));
		Assert.Equal(2, Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(updated.Address)).Revision);
	}

	[Test]
	public void WithMetadata_PromotesRevision0ShieldedUnknownReceiverAddress()
	{
		UnifiedAddress withUnknownReceiver = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("utest1rdzp4cfk7nteeuuta5xe9p8thxcljtxmhknlvnqp2mhx2k5re2z9kdvmsszxfx49e9v56ycxwf8u40tvj3av8jyenjjekaz4vku2hcnp8mdqcjpgcs"));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = withUnknownReceiver.WithMetadata(metadata);

		Assert.Equal(0, withUnknownReceiver.Revision);
		Assert.Equal(ZcashNetwork.TestNet, withUnknownReceiver.Network);
		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tutest1", updated.Address);
		Assert.Equal(withUnknownReceiver.GetPoolReceiver<OrchardReceiver>(), updated.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, withUnknownReceiver.IsMatch(updated));
	}

	[Test]
	public void WithMetadata_LargeUnrecognizedReceiver_DoesNotOverflow()
	{
		UnifiedAddress orchard = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(ValidUnifiedAddressOrchard));
		string encoded = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LargeUnknownReceiverUnifiedAddress.txt")).Trim();
		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(encoded));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = decoded.WithMetadata(metadata);

		Assert.True(encoded.Length > 1_500_000);
		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tu1", updated.Address);
		Assert.Equal(orchard.GetPoolReceiver<OrchardReceiver>(), updated.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, decoded.IsMatch(updated));
	}

	[Test]
	public void WithMetadata_RemovesIgnoredOptionalMetadata()
	{
		const string address = "zu1d4k4xwl46nv5n004k7fh3qplc83xeyzrwn2cn682ndcdu6vhfepes5nsk0kxdn0xuluj5n5zdr5et6s36sjtmk6fej6gchqf6aqf4fqam3f9c";
		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.Equal(UnifiedEncodingMetadata.Default, decoded.Metadata);

		UnifiedAddress cleared = decoded.WithMetadata(UnifiedEncodingMetadata.Default);
		Assert.NotEqual(address, cleared.Address);
		Assert.False(cleared.HasIgnoredMetadata);
		Assert.Equal(UnifiedEncodingMetadata.Default, cleared.Metadata);
		Assert.Equal(2, decoded.Revision);
		Assert.Equal(2, cleared.Revision);
		Assert.StartsWith("zu1", cleared.Address);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), cleared.GetPoolReceiver<OrchardReceiver>());

		UnifiedAddress redecoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(cleared.Address));
		Assert.False(redecoded.HasIgnoredMetadata);
		Assert.Equal(cleared.Address, redecoded.WithMetadata(UnifiedEncodingMetadata.Default).Address);
	}

	[Test]
	public void Create_ClearsIgnoredOptionalMetadataOnCompoundAddress()
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		ZcashAddress sapling = ZcashAddress.Decode(ValidUnifiedAddressSapling);
		string address = UnifiedEncoding.EncodeItems(
			"u",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(sapling.UnifiedTypeCode, GetReceiverBytes(sapling)),
				(0xc0, new byte[] { 0x01 }),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.Equal(2, decoded.Receivers.Count);

		UnifiedAddress created = UnifiedAddress.Create(decoded);
		Assert.False(created.HasIgnoredMetadata);
		Assert.NotEqual(address, created.Address);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), created.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(decoded.GetPoolReceiver<SaplingReceiver>(), created.GetPoolReceiver<SaplingReceiver>());
	}

	[Test]
	public void Create_ClearsIgnoredOptionalMetadataPreservingRevision2()
	{
		const string address = "zu1d4k4xwl46nv5n004k7fh3qplc83xeyzrwn2cn682ndcdu6vhfepes5nsk0kxdn0xuluj5n5zdr5et6s36sjtmk6fej6gchqf6aqf4fqam3f9c";
		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.Equal(2, decoded.Revision);
		Assert.Equal(1, decoded.Receivers.Count);

		UnifiedAddress created = UnifiedAddress.Create(decoded);
		Assert.False(created.HasIgnoredMetadata);
		Assert.Equal(2, created.Revision);
		Assert.StartsWith("zu1", created.Address);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), created.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(2, Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(created.Address)).Revision);
	}

	[Test]
	public void Create_ClearsIgnoredOptionalMetadataPreservingRevision2WhenRecognizedMetadataPresent()
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		byte[] expirationHeight = new byte[4];
		BitUtilities.WriteLE(1_000_000u, expirationHeight);
		string address = UnifiedEncoding.EncodeItems(
			"zu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(0xc0, new byte[] { 0x01 }),
				(UnifiedTypeCodes.ExpirationByBlockHeightTypeCode, expirationHeight),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.Equal(2, decoded.Revision);
		Assert.Equal(1_000_000u, decoded.Metadata.ExpirationHeight);
		Assert.Equal(1, decoded.Receivers.Count);

		UnifiedAddress created = UnifiedAddress.Create(decoded);
		Assert.False(created.HasIgnoredMetadata);
		Assert.Equal(UnifiedEncodingMetadata.Default, created.Metadata);
		Assert.Equal(2, created.Revision);
		Assert.StartsWith("zu1", created.Address);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), created.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(2, Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(created.Address)).Revision);
	}

	[Test]
	public void Create_PreservesRevision2WhenReplacingRecognizedMetadata()
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		byte[] expirationHeight = new byte[4];
		BitUtilities.WriteLE(1_000_000u, expirationHeight);
		string address = UnifiedEncoding.EncodeItems(
			"zu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(UnifiedTypeCodes.ExpirationByBlockHeightTypeCode, expirationHeight),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.False(decoded.HasIgnoredMetadata);
		Assert.Equal(2, decoded.Revision);
		Assert.Equal(1_000_000u, decoded.Metadata.ExpirationHeight);

		UnifiedAddress created = UnifiedAddress.Create(decoded);
		Assert.Equal(UnifiedEncodingMetadata.Default, created.Metadata);
		Assert.Equal(2, created.Revision);
		Assert.StartsWith("zu1", created.Address);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), created.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void WithMetadata_PreservesUnrecognizedReceiver()
	{
		UnifiedAddress withUnknownReceiver = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu1ht2yjds26tv207g7cc97yyc5xjcvtgvgv50d9x4cxep3tyc0qrpmq2um2n3m6s9alkwrk5ye2xntv4cjjea5t9jfl3fd7rsxglj8panmntj2alpph5ctlk2fuhqlx9un4lyzp5z988yrwg"));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = withUnknownReceiver.WithMetadata(metadata);

		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tu1", updated.Address);
		Assert.Equal(withUnknownReceiver.GetPoolReceiver<OrchardReceiver>(), updated.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, withUnknownReceiver.IsMatch(updated));
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(updated, ZcashAddress.Decode(ValidUnifiedAddressSapling)));
	}

	[Test]
	public void Decode_AcceptsRevision2ZuWithUnknownReceiver()
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		string address = UnifiedEncoding.EncodeItems(
			"zu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(0x05, new byte[32]),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.Equal(2, decoded.Revision);
		Assert.StartsWith("zu1", decoded.Address);
		Assert.True(decoded.HasUnrecognizedReceiver);
		Assert.Equal(orchard.GetPoolReceiver<OrchardReceiver>(), decoded.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void WithMetadata_UsesTuPrefixForUnknownReceivers()
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		string address = UnifiedEncoding.EncodeItems(
			"zu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(0x05, new byte[32]),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = decoded.WithMetadata(metadata);

		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tu1", updated.Address);
		Assert.True(updated.HasUnrecognizedReceiver);
		Assert.Equal(orchard.GetPoolReceiver<OrchardReceiver>(), updated.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, decoded.IsMatch(updated));
	}

	[Test]
	public void Decode_AcceptsUnknownReceiver0xFD()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu157tpr80x9tgx6emfffwsvvae0x9q4nct6aw65frm7x5e56zn8xzklvcvp6xld95l34szs5jcy4wy76d6kadqgslpazhv87wxpypqfkdacxctjl4vy5539nxrpddz38xgcjyvf238mr7gw6qsrnnaay2x8yuq7vcq2j"));
		Assert.Equal(2, ua.Revision);
		Assert.Equal(ZcashAddress.Decode(ValidUnifiedAddressOrchard).GetPoolReceiver<OrchardReceiver>(), ua.GetPoolReceiver<OrchardReceiver>());
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(ua, ZcashAddress.Decode(ValidUnifiedAddressSapling)));
	}

	[Test]
	public void Decode_RejectsNonCanonicalCompactSizeTypeCode()
	{
		Assert.False(ZcashAddress.TryDecode("tu1znrq8rx8u3s99w93srslre0x2hwp3n8cz9t8u35msu5sgxe2d39qpsan8vkke3ze5r8ec7u2deldf23fwhs95z63qg3", out _, out _, out _));
		Assert.True(ZcashAddress.TryDecode("tu1xutrwp58eyuhxztt0ek2vhlpna77cnrwuapna83lrhsmxcfrs58zzy89t2sk0c0d2t2est09d8neuh864u0adx2g", out _, out _, out _));
	}

	[Test]
	public void Create_RejectsSproutAddresses()
	{
		// Per the spec, sprout addresses are not allowed.
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidSaplingAddress),
			ZcashAddress.Decode(ValidSproutAddress),
		}));
	}

	[Test]
	public void Create_RejectsP2SHandP2PKHTogether()
	{
		// Per the spec, only one transparent address (of either type) is allowed in a UA.
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidSaplingAddress),
			ZcashAddress.Decode(ValidTransparentP2SHAddress),
			ZcashAddress.Decode(ValidTransparentP2PKHAddress),
		}));
	}

	[Test]
	public void Create_RejectsTwoSaplings()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidSaplingAddress),
			ZcashAddress.Decode(ValidSaplingAddress2),
		}));
	}

	/// <summary>
	/// Verifies an exception when one of the receivers is itself a unified address that contains multiple receivers.
	/// </summary>
	[Test]
	public void Create_WithCompoundUnifiedReceiver()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidUnifiedAddressOrchardSapling),
			ZcashAddress.Decode(ValidUnifiedAddressOrchardSaplingTransparentP2PKH),
		}));
	}

	[Test]
	public void Create()
	{
		var addr = UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidUnifiedAddressOrchard),
			ZcashAddress.Decode(ValidSaplingAddress),
			ZcashAddress.Decode(ValidTransparentP2PKHAddress),
		});
		Assert.Equal(ValidUnifiedAddressOrchardSaplingTransparentP2PKH, addr.ToString());

		addr = UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidUnifiedAddressOrchard),
			ZcashAddress.Decode(ValidSaplingAddress),
			ZcashAddress.Decode(ValidTransparentP2SHAddress),
		});
		Assert.Equal(ValidUnifiedAddressOrchardSaplingTransparentP2SH, addr.ToString());
	}

	[Test]
	public void Create_OrchardSapling_TestNet()
	{
		var addr = UnifiedAddress.Create(
			new[]
			{
				ZcashAddress.Decode(ValidUnifiedAddressOrchardTestNet),
				ZcashAddress.Decode(ValidSaplingAddressTestNet),
			});
		this.logger.WriteLine(addr.Address);
		Assert.Equal(ZcashNetwork.TestNet, addr.Network);
		Assert.Equal(0, addr.Revision);
		Assert.StartsWith("utest1", addr.Address);
		Assert.Equal(ValidUnifiedAddressOrchardSaplingTestNet, addr.ToString());
	}

	[Test]
	public void Create_OrchardOnly_TestNet()
	{
		var addr = UnifiedAddress.Create(
			new[]
			{
				ZcashAddress.Decode(ValidUnifiedAddressOrchardTestNet),
			});
		this.logger.WriteLine(addr.Address);
		Assert.Equal(ZcashNetwork.TestNet, addr.Network);
		Assert.StartsWith("utest1", addr.Address);
		Assert.Equal(ValidUnifiedAddressOrchardTestNet, addr.ToString());
	}

	[Test]
	public void Create_RejectsMixedNetworks()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidSaplingAddressTestNet),
			ZcashAddress.Decode(ValidUnifiedAddressOrchard),
		}));
	}

	[Test]
	public void Create_OrchardOnly()
	{
		var addr = UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidUnifiedAddressOrchard),
		});
		this.logger.WriteLine(addr.Address);
		Assert.Equal(0, addr.Revision);
		Assert.Equal(ValidUnifiedAddressOrchard, addr.ToString());
	}

	[Test]
	public void Create_SaplingOnly()
	{
		var addr = UnifiedAddress.Create(new[]
		{
			ZcashAddress.Decode(ValidSaplingAddress),
		});
		this.logger.WriteLine(addr.Address);
		Assert.Equal(ZcashNetwork.MainNet, addr.Network);
		Assert.Equal(0, addr.Revision);
		Assert.Equal(ValidUnifiedAddressSapling, addr.ToString());
	}

	[Test]
	public void Create_SaplingOnly_TestNet()
	{
		var addr = UnifiedAddress.Create(
			new[]
			{
				ZcashAddress.Decode(ValidSaplingAddressTestNet),
			});
		this.logger.WriteLine(addr.Address);
		Assert.Equal(ZcashNetwork.TestNet, addr.Network);
		Assert.StartsWith("utest1", addr.Address);
		Assert.Equal(ValidUnifiedAddressSaplingTestNet, addr.ToString());
	}

	[Test, MatrixDataSource]
	public void TryCreate_TryDecode_TransparentOnly(ZcashNetwork network)
	{
		string expectedHRP = network switch
		{
			ZcashNetwork.MainNet => "tu",
			ZcashNetwork.TestNet => "tutest",
			_ => throw new ArgumentOutOfRangeException(nameof(network)),
		};

		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, network));

		DiversifierIndex index = default;
		Assert.True(UnifiedAddress.TryCreate(ref index, [account.IncomingViewing.Transparent!], out UnifiedAddress? address));
		this.logger.WriteLine(address);
		Assert.Equal(2, address.Revision);
		Assert.NotNull(address.GetPoolReceiver<TransparentP2PKHReceiver>());
		Assert.StartsWith($"{expectedHRP}1", address.Address); // Transparent-only UAs use the Revision 2 tu prefix.

		Assert.True(ZcashAddress.TryDecode(address.Address, out _, out _, out ZcashAddress? address2));
		Assert.Equal(address, address2);
	}

	[Test]
	public void TryCreate_SaplingOnly()
	{
		// The particular mnemonic used here has a sapling key that doesn't produce a valid diversifier until index 3.
		// But we're excluding sapling from this UA, so we expect a 0 index UA.
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex index = default;
		Assert.True(UnifiedAddress.TryCreate(ref index, [account.IncomingViewing.Sapling!], out UnifiedAddress? address));
		Assert.Equal(3, index.ToBigInteger());

		AssertAddressIndex(account, index, address);
	}

	[Test]
	public void TryCreate_WithoutNonZeroSaplingComponent()
	{
		// The particular mnemonic used here has a sapling key that doesn't produce a valid diversifier until index 3.
		// But we're excluding sapling from this UA, so we expect a 0 index UA.
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex index = default;
		Assert.True(UnifiedAddress.TryCreate(ref index, [account.IncomingViewing.Orchard!, account.IncomingViewing.Transparent!], out UnifiedAddress? address));
		Assert.Equal(default, index);

		AssertAddressIndex(account, index, address);
	}

	[Test]
	public void TryCreate_MatchingIndexedReceivers()
	{
		// The particular mnemonic used here has a sapling key that doesn't produce a valid diversifier until index 3.
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex index = default;
		Assert.True(UnifiedAddress.TryCreate(ref index, [account.IncomingViewing.Orchard!, account.IncomingViewing.Sapling!, account.IncomingViewing.Transparent!], out UnifiedAddress? address));

		AssertAddressIndex(account, index, address);
	}

	[Test]
	public void TryCreate_TooHighForTransparent()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex index = new(ulong.MaxValue);
		Assert.False(UnifiedAddress.TryCreate(ref index, [account.IncomingViewing.Orchard!, account.IncomingViewing.Sapling!, account.IncomingViewing.Transparent!], out UnifiedAddress? address));
		Assert.Null(address);
	}

	[Test]
	public void Network_AfterParse()
	{
		Assert.Equal(ZcashNetwork.MainNet, ZcashAddress.Decode(ValidUnifiedAddressSapling).Network);
		Assert.Equal(ZcashNetwork.TestNet, ZcashAddress.Decode(ValidUnifiedAddressSaplingTestNet).Network);
	}

	[Test, MethodDataSource(nameof(InvalidAddresses))]
	public void TryDecode_Invalid(string address)
	{
		Assert.False(ZcashAddress.TryDecode(address, out _, out _, out _));
	}

	[Test]
	[Arguments(253402300799UL)]
	[Arguments(253402300800UL)]
	[Arguments(ulong.MaxValue)]
	public void MetadataEncoding_PreservesFullExpiryTimestampRange(ulong seconds)
	{
		ZcashAddress orchard = ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		byte[] expiry = new byte[8];
		BitUtilities.WriteLE(seconds, expiry);
		string address = UnifiedEncoding.EncodeItems(
			"zu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(UnifiedTypeCodes.ExpirationByUnixTimeTypeCode, expiry),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.Equal(seconds, decoded.Metadata.ExpirationTimeSeconds);
		if (seconds <= 253402300799UL)
		{
			Assert.Equal(DateTimeOffset.FromUnixTimeSeconds((long)seconds), decoded.Metadata.ExpirationDate);
		}
		else
		{
			Assert.Null(decoded.Metadata.ExpirationDate);
		}

		UnifiedAddress reencoded = UnifiedAddress.Create(decoded.Receivers, decoded.Metadata);
		Assert.Equal(seconds, reencoded.Metadata.ExpirationTimeSeconds);
		Assert.True(UnifiedEncoding.TryDecode(reencoded.Address, out _, out IReadOnlyList<UnifiedEncoding.UnknownElement>? elements, out _, out _));
		UnifiedEncoding.UnknownElement expiryElement = Assert.Single(elements, element => element.UnifiedTypeCode == UnifiedTypeCodes.ExpirationByUnixTimeTypeCode);
		Assert.Equal(expiry, expiryElement.Content.ToArray());
	}

	[Test]
	[Arguments(ValidSaplingAddress)]
	[Arguments(ValidUnifiedAddressOrchard)]
	[Arguments(ValidTransparentP2PKHAddress)]
	public void MetadataEncoding(string address)
	{
		UnifiedEncodingMetadata metadata = new()
		{
			ExpirationDate = DateTimeOffset.UtcNow.AddDays(30),
			ExpirationHeight = 1_000_000,
		};

		UnifiedAddress ua = UnifiedAddress.Create([ZcashAddress.Decode(address)], metadata);
		this.logger.WriteLine(ua);
		Assert.Equal(metadata, ua.Metadata);
		Assert.Equal(2, ua.Revision);
		Assert.StartsWith(address == ValidTransparentP2PKHAddress ? "tu1" : "zu1", ua.Address);
		Assert.Equal(metadata, ((UnifiedAddress)ZcashAddress.Decode(ua.Address)).Metadata);
	}

	[Test]
	[Arguments(ValidSaplingAddress)]
	[Arguments(ValidUnifiedAddressOrchard)]
	public void WithMetadata(string address)
	{
		UnifiedEncodingMetadata metadata = new()
		{
			ExpirationDate = DateTimeOffset.UtcNow.AddDays(30),
			ExpirationHeight = 1_000_000,
		};

		UnifiedAddress ua = UnifiedAddress.Create(ZcashAddress.Decode(address))
			.WithMetadata(metadata);

		Assert.Equal(metadata, ua.Metadata);
		Assert.Equal(2, ua.Revision);
		Assert.StartsWith("zu1", ua.Address);
		Assert.Equal(metadata, ((UnifiedAddress)ZcashAddress.Decode(ua.Address)).Metadata);
	}

	[Test]
	public void WithMetadata_Transparent()
	{
		UnifiedEncodingMetadata metadata = new()
		{
			ExpirationDate = DateTimeOffset.UtcNow.AddDays(30),
			ExpirationHeight = 1_000_000,
		};
		UnifiedEncodingMetadata metadata2 = metadata with
		{
			ExpirationHeight = 1_000_001,
		};

		// A UA with only a transparent receiver is too short for a UA.
		// Metadata is required to make the encoding longer so that it is allowed.
		UnifiedAddress ua = UnifiedAddress.Create([ZcashAddress.Decode(ValidTransparentP2PKHAddress)], metadata)
			.WithMetadata(metadata2);

		Assert.Equal(metadata2, ua.Metadata);
		Assert.Equal(2, ua.Revision);
		Assert.StartsWith("tu1", ua.Address);
		Assert.Equal(metadata2, ((UnifiedAddress)ZcashAddress.Decode(ua.Address)).Metadata);
	}

	internal static void AssertAddressIndex(ZcashAccount account, DiversifierIndex expectedIndex, UnifiedAddress address)
	{
		if (address.GetPoolReceiver<OrchardReceiver>() is OrchardReceiver orchard)
		{
			Assert.True(account.IncomingViewing.Orchard!.TryGetDiversifierIndex(orchard, out DiversifierIndex? actualOrchardIndex));
			Assert.Equal(expectedIndex, actualOrchardIndex);
		}

		if (address.GetPoolReceiver<SaplingReceiver>() is SaplingReceiver sapling)
		{
			Assert.True(account.IncomingViewing.Sapling!.TryGetDiversifierIndex(sapling, out DiversifierIndex? actualSaplingIndex));
			Assert.Equal(expectedIndex, actualSaplingIndex);
		}

		if (address.GetPoolReceiver<TransparentP2PKHReceiver>() is TransparentP2PKHReceiver actualTransparentReceiver)
		{
			TransparentP2PKHReceiver expectedTransparentReceiver = account.IncomingViewing.Transparent!.GetReceivingKey(checked((uint)expectedIndex.ToBigInteger())).DefaultAddress.GetPoolReceiver<TransparentP2PKHReceiver>()!.Value;
			Assert.Equal(expectedTransparentReceiver, actualTransparentReceiver);
		}
	}

	private static byte[] GetReceiverBytes(ZcashAddress address)
	{
		byte[] bytes = new byte[address.ReceiverEncodingLength];
		address.GetReceiverEncoding(bytes);
		return bytes;
	}
}
