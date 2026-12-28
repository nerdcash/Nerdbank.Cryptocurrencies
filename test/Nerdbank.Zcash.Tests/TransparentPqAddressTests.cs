// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using Nerdbank.Cryptocurrencies;

public class TransparentPqAddressTests : TestBase
{
	/// <summary>
	/// Testnet Revision 2 <c>tu</c> address from the upstream <c>zcash_address</c> test
	/// <c>testnet_tu_address_with_typecode_4_roundtrips</c>.
	/// </summary>
	private const string UpstreamTestNetOrchardAndPq = "tutest1zrphze6tmkl60jytvaj5cp088kzlz6t698ey8m5ym9an9d03spemy6pjssejp8485mspu0d8wws84namazud8edmhe55z25hcauuhc4uy5hqew5t5kjq24a2xc5x7w9k93p85ddp0m5d3qxvuagm4td39yn4vgzh";

	/// <summary>
	/// Mainnet Revision 2 <c>tu</c> address carrying only the ZIP-273 worked-example PQ receiver.
	/// </summary>
	private const string SpecExampleMainNetPqOnly = "tu1xutrwp58eyuhxztt0ek2vhlpna77cnrwuapna83lrhsmxcfrs58zzy89t2sk0c0d2t2est09d8neuh864u0adx2g";

	/// <summary>
	/// Testnet Revision 2 <c>tu</c> address carrying only the ZIP-273 worked-example PQ receiver.
	/// </summary>
	private const string SpecExampleTestNetPqOnly = "tutest12qh6pvgs62udvmgmlfv782s00v5zgjdn8zezxnmeslhwcew2k4xkfac3gtvrpdvs948m9njpyn09lx5w7c5c2tka";

	/// <summary>
	/// The single-key body from the ZIP-273 worked example.
	/// </summary>
	private static readonly byte[] SpecExampleBody = Convert.FromHexString("28c7dafd90b356690c2fc2e5f89bbe5174172acde07a43fca7707acc43382bdc05806b20424cc28f12ba");

	/// <summary>
	/// The commitment from the worked example in ZIP-273.
	/// </summary>
	private static readonly byte[] SpecExampleCommitment = Convert.FromHexString("17dd8d3d7131697cd5ed50ee385fa59086385a1ae1297a4c4f90edd7b0608ac2");

	private readonly ITestOutputHelper logger;

	public TransparentPqAddressTests()
	{
		this.logger = TestOutputHelper.Instance;
	}

	[Test, MatrixDataSource]
	public void Create_RoundTrip(ZcashNetwork network)
	{
		TransparentPqReceiver receiver = CreateSpecReceiver();
		TransparentPqAddress address = new(receiver, network);
		this.logger.WriteLine(address);

		Assert.Equal(network, address.Network);
		Assert.Equal(2, address.Revision);
		Assert.False(address.HasShieldedReceiver);
		Assert.StartsWith(network == ZcashNetwork.MainNet ? "tu1" : "tutest1", address.Address);
		Assert.Equal(network == ZcashNetwork.MainNet ? SpecExampleMainNetPqOnly : SpecExampleTestNetPqOnly, address.Address);
		Assert.Equal(receiver, address.GetPoolReceiver<TransparentPqReceiver>());
		Assert.Null(address.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(TransparentPqReceiver.BonsaiScheme, receiver.Scheme);
		Assert.True(SpecExampleCommitment.AsSpan().SequenceEqual(receiver.Commitment));

		ZcashAddress decoded = ZcashAddress.Decode(address.Address);
		TransparentPqAddress parsed = Assert.IsAssignableFrom<TransparentPqAddress>(decoded);
		Assert.Equal(address.Address, parsed.Address);
		Assert.Equal(receiver, parsed.GetPoolReceiver<TransparentPqReceiver>());
		Assert.Equal(address, parsed);
	}

	[Test]
	public void SpecExampleCommitment_MatchesZip273Body()
	{
		Span<byte> hash = stackalloc byte[32];
		Blake2B.ComputeHash(SpecExampleBody, hash, new Blake2B.Config { Personalization = "ZcashIP273Script"u8, OutputSizeInBytes = 32 });
		Assert.True(SpecExampleCommitment.AsSpan().SequenceEqual(hash));
	}

	[Test]
	public void Decode_UpstreamTestNetOrchardAndPq()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(UpstreamTestNetOrchardAndPq));
		Assert.Equal(UpstreamTestNetOrchardAndPq, ua.Address);
		Assert.Equal(ZcashNetwork.TestNet, ua.Network);
		Assert.Equal(2, ua.Revision);
		Assert.True(ua.HasShieldedReceiver);
		Assert.Equal(2, ua.Receivers.Count);
		Assert.IsAssignableFrom<OrchardAddress>(ua.Receivers[0]);
		Assert.IsAssignableFrom<TransparentPqAddress>(ua.Receivers[1]);
		Assert.NotNull(ua.GetPoolReceiver<OrchardReceiver>());
		Assert.NotNull(ua.GetPoolReceiver<TransparentPqReceiver>());
		Assert.Null(ua.GetPoolReceiver<SaplingReceiver>());
		Assert.Null(ua.GetPoolReceiver<TransparentP2PKHReceiver>());
	}

	[Test]
	public void Create_OrchardAndPq_PrefersOrchard()
	{
		OrchardAddress orchard = (OrchardAddress)ZcashAddress.Decode(ValidUnifiedAddressOrchard);
		TransparentPqAddress pq = new(CreateSpecReceiver());
		UnifiedAddress ua = UnifiedAddress.Create(orchard, pq);
		this.logger.WriteLine(ua);

		Assert.Equal(2, ua.Revision);
		Assert.StartsWith("tu1", ua.Address);
		Assert.True(ua.HasShieldedReceiver);
		Assert.Equal(new ZcashAddress[] { orchard, pq }, ua.Receivers);
		Assert.Equal(orchard.GetPoolReceiver<OrchardReceiver>(), ua.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(pq.GetPoolReceiver<TransparentPqReceiver>(), ua.GetPoolReceiver<TransparentPqReceiver>());

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(ua.Address));
		Assert.Equal(ua.Address, decoded.Address);
		Assert.Equal(ua.GetPoolReceiver<TransparentPqReceiver>(), decoded.GetPoolReceiver<TransparentPqReceiver>());
		Assert.Equal(ua.GetPoolReceiver<OrchardReceiver>(), decoded.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void Create_OrchardAndPq_TestNet()
	{
		OrchardAddress orchard = (OrchardAddress)ZcashAddress.Decode(ValidUnifiedAddressOrchardTestNet);
		TransparentPqAddress pq = new(CreateSpecReceiver(), ZcashNetwork.TestNet);
		UnifiedAddress ua = UnifiedAddress.Create(orchard, pq);

		Assert.StartsWith("tutest1", ua.Address);
		Assert.Equal(ZcashNetwork.TestNet, ua.Network);
		Assert.Equal(2, ua.Revision);
	}

	[Test]
	public void UnknownScheme_IsAccepted()
	{
		byte[] commitment = SpecExampleCommitment;
		TransparentPqReceiver receiver = new(0xFF, commitment);
		TransparentPqAddress address = new(receiver);
		TransparentPqReceiver decoded = ZcashAddress.Decode(address.Address).GetPoolReceiver<TransparentPqReceiver>() ?? throw new InvalidOperationException("Missing PQ receiver.");
		Assert.Equal((byte)0xFF, decoded.Scheme);
	}

	[Test]
	public void Receiver_RejectsWrongLength()
	{
		Assert.Throws<ArgumentException>(() => new TransparentPqReceiver(new byte[32]));
		Assert.Throws<ArgumentException>(() => new TransparentPqReceiver(new byte[34]));
		Assert.Throws<ArgumentException>(() => new TransparentPqReceiver(1, new byte[31]));
	}

	[Test]
	public void Create_RejectsPqWithSapling()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(
			ZcashAddress.Decode(ValidSaplingAddress),
			new TransparentPqAddress(CreateSpecReceiver())));
	}

	[Test]
	public void Create_RejectsPqWithP2PKH()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(
			ZcashAddress.Decode(ValidTransparentP2PKHAddress),
			new TransparentPqAddress(CreateSpecReceiver()),
			ZcashAddress.Decode(ValidUnifiedAddressOrchard)));
	}

	[Test]
	public void Create_RejectsPqWithP2SH()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(
			ZcashAddress.Decode(ValidTransparentP2SHAddress),
			new TransparentPqAddress(CreateSpecReceiver())));
	}

	[Test]
	public void Create_RejectsDuplicatePq()
	{
		TransparentPqAddress first = new(CreateSpecReceiver());
		byte[] otherCommitment = SpecExampleCommitment.ToArray();
		otherCommitment[0] ^= 0xFF;
		TransparentPqAddress second = new(new TransparentPqReceiver(TransparentPqReceiver.BonsaiScheme, otherCommitment));
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(first, second));
	}

	[Test]
	public void Create_RejectsMixedNetworks()
	{
		Assert.Throws<ArgumentException>(() => UnifiedAddress.Create(
			new TransparentPqAddress(CreateSpecReceiver(), ZcashNetwork.MainNet),
			ZcashAddress.Decode(ValidUnifiedAddressOrchardTestNet)));
	}

	[Test]
	public void Zip321_RoundTrip_RejectsMemo()
	{
		TransparentPqAddress address = new(CreateSpecReceiver());
		var request = new Zip321PaymentRequestUris.PaymentRequest(new Zip321PaymentRequestUris.PaymentRequestDetails(address)
		{
			Amount = 1.25m,
		});

		Assert.True(Zip321PaymentRequestUris.PaymentRequest.TryParse(request.ToString(), out Zip321PaymentRequestUris.PaymentRequest? parsed, out _, out _));
		Assert.Equal(address.Address, parsed!.Payments[0].Address.Address);

		var withMemo = new Zip321PaymentRequestUris.PaymentRequest(new Zip321PaymentRequestUris.PaymentRequestDetails(address)
		{
			Amount = 1.25m,
			Memo = Memo.FromMessage("not allowed"),
		});
		Assert.False(Zip321PaymentRequestUris.PaymentRequest.TryParse(withMemo.ToString(), out _, out _, out _));
	}

	[Test]
	public void IsMatch_PqReceivers()
	{
		TransparentPqAddress left = new(CreateSpecReceiver());
		TransparentPqAddress same = new(CreateSpecReceiver());
		byte[] otherCommitment = SpecExampleCommitment.ToArray();
		otherCommitment[0] ^= 0xFF;
		TransparentPqAddress different = new(new TransparentPqReceiver(TransparentPqReceiver.BonsaiScheme, otherCommitment));

		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound, left.IsMatch(same));
		Assert.Equal(ZcashAddress.Match.MismatchingReceiversFound, left.IsMatch(different));

		ZcashAddress pqWithUnknown = ZcashAddress.Decode("tu1k45kuck9dgmjg2unen2u2jk7v545u4nh8q7wmrhjygx7gntpn3ef3shq07sewa55q4fagqs7enn0jj4rhc3d0vc7jv5s2kyx8m");
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound | ZcashAddress.Match.UniqueReceiverTypesInTestAddress, left.IsMatch(pqWithUnknown));
		Assert.Equal(ZcashAddress.Match.MatchingReceiversFound | ZcashAddress.Match.UniqueReceiverTypesInReceivingAddress, pqWithUnknown.IsMatch(left));

		ZcashAddress unknownOnly = ZcashAddress.Decode("tu1m62k3rtl3q9rlffx7zcyawcsuggz5updyxfv7qjd0phn9tp97erx2zfw2dnup7zx2fh04uyqtsths09jrnxvrt");
		ZcashAddress unknownOnlyOther = ZcashAddress.Decode("tu1qx2ggtzerhp5jvrxk839gsra4hzkjqtmjrsz6xq2eef6vtlt48su3wu0sh94v9tdagqhejwm7z9x5tgq43u7vl");
		Assert.Equal(ZcashAddress.Match.MismatchingReceiversFound, unknownOnly.IsMatch(unknownOnlyOther));
	}

	[Test]
	[Arguments("zu1sd4uc7zaht52j2ts38pa4x7yyrpftnnv27ay38wsnelzktxk76y2zdv0f624vkfl7s8km5p8wka9q6vtm5h82clq")]
	[Arguments("zu18m3zhwfnqppkqvh85qss9jfgmvyhp67wtx3p4hdp8fp0nrfrczu4eqf5avgvfg9m6gk6y4rdv5xa7u5665mljm3f7c89jy7hknrlvauwvy6nyc8z6kdm326d60sgmwlm7cnf6j7dsgcepd9z6gd833uhr5vlrka2")]
	[Arguments("tu1xa5j2egwz7fp7sndjj9tsxuw76wmql4tnmd8apput2pr5g3vr4gp6rj4hjvn6wkqm4hl934z3lfrwj888rnuev")]
	[Arguments("tu1fsxvncrd6h9qtgh4cymj8j8h5j88g8s5w239avxa50wfr2pxrlkxw0mm4z52a76yz2rzztss2ra9w2exaxasxgrrt2tl6d3f9jkgycpc0qyz40fdnzqt694csrp")]
	[Arguments("tu1yg00xufwl6a7cvprarflmg4tqgr8ft74zprna02dwf72lshkydw8ggdnx3w9fdh7av58l8kuk008qee9fr5c2k23zey7nltttxvmheqafgd4uts5xfldnus7d98s2dcmd6uftake2ntefeuwnlt5vt29gy83f35v")]
	[Arguments("u1n7vetea73wqnx6lru8fke0plu23lzaxm7nmdkg7pcgn5rmqmwh7sng4sdzu4nvqe2ul0s4n9nhsgetr8p5xpamnn")]
	[Arguments("tu1wmh32kr8v3qnceqecvvh450p0jm2krfatftrjt898u45kt8acha5y7cd3z933f3jlt6yv9a6h7rrrkhdd652lvvyk8len8n4cnlw6a")]
	[Arguments("tu1c05tnvjnexvmwu8pzltkas2myd536ap06n3cz8e2w060gl5ven3uqdnaylv6clwruc9e2pcm87hzjrs6qr49w3h75d7scwssw385qew8nu0zwm2s2t5wkyduhf98pq8vq2qkxmd450vuwmch9uep68jzgx2dxnm6ufs3at7k6svh5qa0jjxqd8zxt007ejyfm0uphkaqdwpqusaehrz8jpwtsjvzwm7etygp907u")]
	[Arguments("tu1r8n8xsf53a8ax2dtess36kgkr353gpnzsh2xhdp0uy9ezgwuhpn4v465dp0vuzfl9qkuedyqlhcku2wkuv08sgd62hdnrlfms8j2wpscs08yvqwnhnqnnulgn8h2wa8t2a0jljkkhn8zdxu2gz6nnt6s0v6nav3d")]
	[Arguments("tu1qy3p2mcvn63pxmsw8zgwlkxm6404mj05rzgq5n9lnttax6vwcjz22kw0fspw2jvmutx064myqkng3kz8xpcaa80e22uaxhe385uuayuvfz4s4xu953aew0lhxudaw3j0ps5t2l2rc8tnxyuqnngwsaf7efdqcq")]
	[Arguments("tutest1zffy4yh4eezpp9p92f90fvqu6wur5ud4f4zp32xweayzrymm5dla69d83wvpxdz6umgdym05t6mx3tg8geunkl40my2u09lfscdc7xzzx8qzyl9s7wzrgqurpmfh6pq3tr0gc6uftct5ru")]
	public void Decode_RejectsInvalidPqOrRevision2Encodings(string address)
	{
		Assert.False(ZcashAddress.TryDecode(address, out _, out _, out _));
	}

	[Test]
	[Arguments("tu1ht2yjds26tv207g7cc97yyc5xjcvtgvgv50d9x4cxep3tyc0qrpmq2um2n3m6s9alkwrk5ye2xntv4cjjea5t9jfl3fd7rsxglj8panmntj2alpph5ctlk2fuhqlx9un4lyzp5z988yrwg")]
	[Arguments("tutest14f77lkzgtckdg6z8uw0yc9l7zu20xevtxxusaagdky6agqx0t7kwjnpykyr569vh9l34f9ezqqyr7c2ql87gt3x02rqjm265qexfnym4mndmprlfcsjjjkwas3pgzutnvv9kllrdwmksjz6guk")]
	[Arguments("tutest1l7y9gz0k6jxtgw0sdfcw4mjvwftpr40exqr0w744kxfgsnatpjkm7nxu2qlhuptkvz4mzsznrrl0gaf3hzqzqndx86gtele8gequr5jsfd8jyacwkrg9rthk9rn7j2zze4gezmmjk9qftf")]
	public void Decode_AcceptsCompactSizeUnknownReceiver(string address)
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.Equal(2, ua.Revision);
		Assert.Single(ua.Receivers);
		Assert.NotNull(ua.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void Decode_AcceptsUnknownReceiverWithoutThrowing()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu10lau6c5aa5ppd43djtq862jsd2za4d2nwd4d9lu9d28pu0rdnw5xanhpmzmgn8qmtdn4rf4sgvyzwqmz26sh82emgz3l2qgrx4zwxfsd9yrmuf4c"));
		Assert.Equal(2, ua.Revision);
		Assert.Equal(ZcashAddress.Decode(ValidUnifiedAddressOrchard).GetPoolReceiver<OrchardReceiver>(), ua.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void Decode_PqWithUnknownReceiver_DoesNotSpecialize()
	{
		ZcashAddress decoded = ZcashAddress.Decode("tu1k45kuck9dgmjg2unen2u2jk7v545u4nh8q7wmrhjygx7gntpn3ef3shq07sewa55q4fagqs7enn0jj4rhc3d0vc7jv5s2kyx8m");
		Assert.IsNotType<TransparentPqAddress>(decoded);
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(decoded);
		Assert.Equal(2, ua.Revision);
		Assert.Equal(CreateSpecReceiver(), ua.GetPoolReceiver<TransparentPqReceiver>());
		Assert.StartsWith("tu1", ua.Address);
	}

	[Test]
	public void Decode_AcceptsRevision2TuOrchardOnly()
	{
		UnifiedAddress orchard = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu1phxl6zxuf2j4q6huqhxvj0rcnq8hf2q4al45vzwdmnda5g262syntypw6770rhep32vckyk4f8u3ezsjwup0v28jk5s5s0gtrgkekpg4"));
		Assert.Equal(2, orchard.Revision);
		Assert.True(orchard.HasShieldedReceiver);
		Assert.StartsWith("tu1", orchard.Address);
		Assert.Equal(ZcashAddress.Decode(ValidUnifiedAddressOrchard).GetPoolReceiver<OrchardReceiver>(), orchard.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void Decode_Revision1PqOnly_PreservesRevision()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("ur1nd4z2g352k4u3mf7s5kw3rm02uslg5kz9xehrtknr8lcmq3tg05wz5qmlkf3v70f8jh9j6f8fs7ls3n3sq240dc0"));
		Assert.Equal(1, ua.Revision);
		Assert.StartsWith("ur1", ua.Address);
		Assert.False(ua.HasShieldedReceiver);
		Assert.Equal(CreateSpecReceiver(), ua.GetPoolReceiver<TransparentPqReceiver>());
		Assert.IsNotType<TransparentPqAddress>(ua);

		UnifiedAddress updated = ua.WithMetadata(new UnifiedEncodingMetadata { ExpirationHeight = 1_000_000 });
		Assert.Equal(2, updated.Revision);
		Assert.StartsWith("tu1", updated.Address);
		Assert.Equal(CreateSpecReceiver(), updated.GetPoolReceiver<TransparentPqReceiver>());
	}

	[Test]
	public void WithMetadata_RejectsPqUnknownReceiverWhenClearingOptionalMetadata()
	{
		UnifiedAddress orchardAndPq = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("u1k0wfghf7mljqsc78p9tmgwz7agqpnp75v3ta3fzm4f5n8m4rf2ptph9nay75t86xhu7nvkvql8vna3wgc6a72usr5f5gt6q9qffx23jq7980va2y9kz72y04z8yjy5epzpdxp5h6w72wqq0d3lrnl9uatgp9kz2r"));
		ZcashAddress orchard = orchardAndPq.Receivers[0];
		ZcashAddress pq = orchardAndPq.Receivers[1];
		string address = UnifiedEncoding.EncodeItems(
			"u",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(orchard.UnifiedTypeCode, GetReceiverBytes(orchard)),
				(pq.UnifiedTypeCode, GetReceiverBytes(pq)),
				(0x05, new byte[32]),
				(0xc0, new byte[] { 0x01 }),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.Equal(0, decoded.Revision);
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.True(decoded.HasUnrecognizedReceiver);
		Assert.Equal(orchardAndPq.GetPoolReceiver<OrchardReceiver>(), decoded.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(CreateSpecReceiver(), decoded.GetPoolReceiver<TransparentPqReceiver>());

		Assert.Throws<InvalidOperationException>(() => decoded.WithMetadata(UnifiedEncodingMetadata.Default));
	}

	[Test]
	public void WithMetadata_RejectsPqAddressWithUnknownReceiver()
	{
		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu1k45kuck9dgmjg2unen2u2jk7v545u4nh8q7wmrhjygx7gntpn3ef3shq07sewa55q4fagqs7enn0jj4rhc3d0vc7jv5s2kyx8m"));
		Assert.True(decoded.HasUnrecognizedReceiver);
		Assert.Equal(CreateSpecReceiver(), decoded.GetPoolReceiver<TransparentPqReceiver>());

		Assert.Throws<InvalidOperationException>(() => decoded.WithMetadata(new UnifiedEncodingMetadata { ExpirationHeight = 1_000_000 }));
	}

	[Test]
	public void TryDecode_RejectsTruncatedExpiryMetadataOnPqAddress()
	{
		TransparentPqReceiver receiver = CreateSpecReceiver();
		byte[] receiverBytes = new byte[TransparentPqReceiver.Length];
		receiver.Encode(receiverBytes);

		string truncatedHeight = UnifiedEncoding.EncodeItems(
			"tu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(UnifiedTypeCodes.TransparentPqP2SH, receiverBytes),
				(UnifiedTypeCodes.ExpirationByBlockHeightTypeCode, new byte[] { 0x01, 0x02, 0x03 }),
			});
		Assert.False(ZcashAddress.TryDecode(truncatedHeight, out _, out _, out _));

		string truncatedTime = UnifiedEncoding.EncodeItems(
			"tu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(UnifiedTypeCodes.TransparentPqP2SH, receiverBytes),
				(UnifiedTypeCodes.ExpirationByUnixTimeTypeCode, new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 }),
			});
		Assert.False(ZcashAddress.TryDecode(truncatedTime, out _, out _, out _));

		string oversizedHeight = UnifiedEncoding.EncodeItems(
			"tu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(UnifiedTypeCodes.TransparentPqP2SH, receiverBytes),
				(UnifiedTypeCodes.ExpirationByBlockHeightTypeCode, new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }),
			});
		Assert.False(ZcashAddress.TryDecode(oversizedHeight, out _, out _, out _));
	}

	[Test]
	public void Decode_AcceptsRevision0OrchardAndPq()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("u1k0wfghf7mljqsc78p9tmgwz7agqpnp75v3ta3fzm4f5n8m4rf2ptph9nay75t86xhu7nvkvql8vna3wgc6a72usr5f5gt6q9qffx23jq7980va2y9kz72y04z8yjy5epzpdxp5h6w72wqq0d3lrnl9uatgp9kz2r"));
		Assert.Equal(0, ua.Revision);
		Assert.True(ua.HasShieldedReceiver);
		Assert.IsAssignableFrom<OrchardAddress>(ua.Receivers[0]);
		Assert.IsAssignableFrom<TransparentPqAddress>(ua.Receivers[1]);
	}

	[Test]
	public void Decode_AcceptsRevision1OrchardAndPq()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("ur1yk0cps7erg4xzq7tlg60mslqcp2l2a4m9sp6sh5u6hgdem7rkr04esuttgczfdqq9x78actsqcgq8kvj806xy3wt755d8mrfyd6wj96ett9w4pp2a3z5a6d0ctknwz4u9t3yk3v40cmfvze5jg99ulpnjst49jf3"));
		Assert.Equal(1, ua.Revision);
		Assert.NotNull(ua.GetPoolReceiver<OrchardReceiver>());
		Assert.NotNull(ua.GetPoolReceiver<TransparentPqReceiver>());
	}

	[Test]
	public void Decode_Revision2ZuOrchardOnly()
	{
		UnifiedAddress orchard = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("zu1a6e7pqffz8gnc2h25g4hu64rd0mn8vah7x8krrveeazym2feaqd5qrjrwzcxste8jm9umnaazjcmnzrc078a76wchdt4dgwlnue9faxj"));
		Assert.Equal(2, orchard.Revision);
		Assert.Equal(ZcashAddress.Decode(ValidUnifiedAddressOrchard).GetPoolReceiver<OrchardReceiver>(), orchard.GetPoolReceiver<OrchardReceiver>());
	}

	[Test]
	public void Decode_Revision2TuP2pkhOnly()
	{
		UnifiedAddress ua = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode("tu1zeqea5v2nk0ztj8689q8ma5ewv6gm983tv3kaee92e2eadlh8k2y7v5fd8puc5az2rm"));
		Assert.Equal(2, ua.Revision);
		Assert.False(ua.HasShieldedReceiver);
		Assert.Equal(ZcashAddress.Decode(ValidTransparentP2PKHAddress).GetPoolReceiver<TransparentP2PKHReceiver>(), ua.GetPoolReceiver<TransparentP2PKHReceiver>());
	}

	[Test]
	public void WithMetadata_RemovesIgnoredOptionalMetadata()
	{
		TransparentPqReceiver receiver = CreateSpecReceiver();
		byte[] receiverBytes = new byte[TransparentPqReceiver.Length];
		receiver.Encode(receiverBytes);
		string address = UnifiedEncoding.EncodeItems(
			"tu",
			new (uint TypeCode, ReadOnlyMemory<byte> Data)[]
			{
				(UnifiedTypeCodes.TransparentPqP2SH, receiverBytes),
				(0xc0, new byte[] { 0x01 }),
			});

		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		Assert.True(decoded.HasIgnoredMetadata);
		Assert.Equal(UnifiedEncodingMetadata.Default, decoded.Metadata);
		Assert.Equal(receiver, decoded.GetPoolReceiver<TransparentPqReceiver>());

		UnifiedAddress cleared = decoded.WithMetadata(UnifiedEncodingMetadata.Default);
		Assert.NotEqual(address, cleared.Address);
		Assert.False(cleared.HasIgnoredMetadata);
		Assert.Equal(2, cleared.Revision);
		Assert.StartsWith("tu1", cleared.Address);
		Assert.Equal(receiver, cleared.GetPoolReceiver<TransparentPqReceiver>());

		UnifiedAddress created = UnifiedAddress.Create(decoded);
		Assert.False(created.HasIgnoredMetadata);
		Assert.Equal(2, created.Revision);
		Assert.StartsWith("tu1", created.Address);
		Assert.Equal(receiver, created.GetPoolReceiver<TransparentPqReceiver>());

		UnifiedAddress redecoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(cleared.Address));
		Assert.False(redecoded.HasIgnoredMetadata);
		Assert.Equal(cleared.Address, redecoded.WithMetadata(UnifiedEncodingMetadata.Default).Address);
	}

	[Test]
	public void WithMetadata_PreservesPqReceiver()
	{
		TransparentPqAddress address = new(CreateSpecReceiver());
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = address.WithMetadata(metadata);

		Assert.StartsWith("tu1", updated.Address);
		Assert.Equal(2, updated.Revision);
		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(address.GetPoolReceiver<TransparentPqReceiver>(), updated.GetPoolReceiver<TransparentPqReceiver>());
		Assert.Equal(metadata, ((UnifiedAddress)ZcashAddress.Decode(updated.Address)).Metadata);
	}

	[Test]
	[Arguments("zu1a6e7pqffz8gnc2h25g4hu64rd0mn8vah7x8krrveeazym2feaqd5qrjrwzcxste8jm9umnaazjcmnzrc078a76wchdt4dgwlnue9faxj", "zu1")]
	[Arguments("tu1phxl6zxuf2j4q6huqhxvj0rcnq8hf2q4al45vzwdmnda5g262syntypw6770rhep32vckyk4f8u3ezsjwup0v28jk5s5s0gtrgkekpg4", "zu1")]
	[Arguments("tu1zeqea5v2nk0ztj8689q8ma5ewv6gm983tv3kaee92e2eadlh8k2y7v5fd8puc5az2rm", "tu1")]
	public void WithMetadata_PreservesRevision2Prefix(string address, string expectedPrefix)
	{
		UnifiedAddress decoded = Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(address));
		UnifiedEncodingMetadata metadata = new() { ExpirationHeight = 1_000_000 };
		UnifiedAddress updated = decoded.WithMetadata(metadata);

		Assert.StartsWith(expectedPrefix, updated.Address);
		Assert.Equal(2, updated.Revision);
		Assert.Equal(metadata, updated.Metadata);
		Assert.Equal(2, Assert.IsAssignableFrom<UnifiedAddress>(ZcashAddress.Decode(updated.Address)).Revision);

		UnifiedAddress restored = updated.WithMetadata(UnifiedEncodingMetadata.Default);
		Assert.StartsWith(expectedPrefix, restored.Address);
		Assert.Equal(2, restored.Revision);
		Assert.Equal(UnifiedEncodingMetadata.Default, restored.Metadata);
		Assert.Equal(decoded.GetPoolReceiver<OrchardReceiver>(), restored.GetPoolReceiver<OrchardReceiver>());
		Assert.Equal(decoded.GetPoolReceiver<TransparentP2PKHReceiver>(), restored.GetPoolReceiver<TransparentP2PKHReceiver>());
	}

	private static TransparentPqReceiver CreateSpecReceiver() => new(TransparentPqReceiver.BonsaiScheme, SpecExampleCommitment);

	private static byte[] GetReceiverBytes(ZcashAddress address)
	{
		byte[] bytes = new byte[address.ReceiverEncodingLength];
		address.GetReceiverEncoding(bytes);
		return bytes;
	}
}
