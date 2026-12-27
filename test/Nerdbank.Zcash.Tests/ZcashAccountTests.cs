// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using Nerdbank.Bitcoin;

public class ZcashAccountTests : TestBase
{
	private static readonly Zip32HDWallet Zip32 = new(Mnemonic, ZcashNetwork.TestNet);
	private readonly ITestOutputHelper logger;

	public ZcashAccountTests()
	{
		this.logger = TestOutputHelper.Instance;
	}

	protected ZcashAccount DefaultAccount { get; } = new(Zip32, 0);

	protected ZcashAccount AlternateAccount { get; } = new(Zip32, 1);

	[Test]
	public void DefaultAccountProperties()
	{
		Assert.Same(Zip32, this.DefaultAccount.HDDerivation?.Wallet);
		Assert.Equal<uint?>(1, this.AlternateAccount.HDDerivation?.AccountIndex);
		Assert.Equal<uint?>(0, this.DefaultAccount.MaxTransparentAddressIndex);

		Assert.NotNull(this.DefaultAccount.Spending?.Orchard);
		Assert.NotNull(this.DefaultAccount.Spending?.Sapling);
		Assert.NotNull(this.DefaultAccount.Spending?.Transparent);
		Assert.NotNull(this.DefaultAccount.FullViewing?.Orchard);
		Assert.NotNull(this.DefaultAccount.FullViewing?.Sapling);
		Assert.NotNull(this.DefaultAccount.FullViewing?.Transparent);
		Assert.NotNull(this.DefaultAccount.IncomingViewing?.Orchard);
		Assert.NotNull(this.DefaultAccount.IncomingViewing?.Sapling);
		Assert.NotNull(this.DefaultAccount.IncomingViewing?.Transparent);
		Assert.NotNull(this.DefaultAccount.DefaultAddress);

		this.logger.WriteLine(this.DefaultAccount.DefaultAddress);
		this.logger.WriteLine(this.DefaultAccount.FullViewing.UnifiedKey);
		this.logger.WriteLine(this.DefaultAccount.IncomingViewing.UnifiedKey);

		Assert.Equal("utest1ryu7uryg2w4rwt3c0gdem8rwpw9lek0gmxxjw30947aptdkrhha5ehdamvrcdkatnfe99g3frywqjzkvqewm6qzn7p7h0a4mkw2cttq70s52xzvc32e88rtcdjgssrwqj037av4t0a48g3x5ruk7fvhv9c27jz4erka6nspytrvrc9qhmx22vefjs63tzsh9xqj3qequpyp4va2c3lu", this.DefaultAccount.DefaultAddress);
		Assert.Equal("uviewtest13psnxefac3rlvsp6tpy6d63qnegf4unum6605jlde55kdvs02hsk50k9ttc039jllw00jhnl2hwvq3tel06a5qrdvd6f9h0njhg3dgtlqgpakn5e9re5xuh4q73tz86exc87d2mfpwrqf8prj472heawygzv6nn6rt6tevaevv7py6ymnfu7qpah26zvqt9qxka87m3mjcansdmn8k7lqfwjzw6wg9rk2ujtece7gguyucl66z7dxjurcmt2cxak3gf78n6y7952ufrw98vww9fm4fgv2c9l7y924wu704t58eyfwfxtss02yjve2weslgdp325wxayq4h06nw3zrql677ynhndvlwtp24zh3twpadeey3ycuhh7qe0nwjs0q0gpd24stgtdwls5suf3wnn40t6ru29k0ccl6mygeg50w4zwahv3xdrnfzeujd70tlfwlp67l253v2mgghmvkvkuc8s0f65fpemx5uyzuw3yl59ycurarst0", this.DefaultAccount.FullViewing.UnifiedKey);
		Assert.Equal("uivktest1hpq6h37kxr8eccyvaefrxsdg9afxs56n748mngy4p70ngv5099vypdzw6p4h6yznfus3856hlgmnv7q0ya5cjq25ysnmr9ulgu3svlr8frw7f59w7sh2tuyqp573p7hujls8s3782z387hq3g0mcw66hwl2j9lwkkxg6gy9gd0hz36vqnmd9z3wl0d4x2pymuq68nzjk3jgcuduvxvvfk7hfv6d6ykp2l5schf7lexhe97jnh3kphxktnclxnqtg8puc4xcrk4lcgn0squ3x3hcu68u9f0uks0spat8ftycw4yxv64h8xhdlnr7kxgfzs5ggxp4wc9fxedvuhzf96jfwlcnrac", this.DefaultAccount.IncomingViewing.UnifiedKey);
	}

	[Test]
	public void GetDiversifiedAddress_TimeBased()
	{
		UnifiedAddress diversified = this.DefaultAccount.GetDiversifiedAddress();
		this.logger.WriteLine($"Default:     {this.DefaultAccount.DefaultAddress}");
		this.logger.WriteLine($"Diversified: {diversified}");
		Assert.NotEqual(this.DefaultAccount.DefaultAddress, diversified);
	}

	[Test]
	public void GetDiversifiedAddress_ManualIndex()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex index = default;
		UnifiedAddress diversified = account.GetDiversifiedAddress(ref index);

		// We happen to know that this particular wallet's sapling key doesn't produce a valid diversifier at index 0.
		Assert.NotEqual(default, index);
		this.logger.WriteLine($"Diversifier index: {index.ToBigInteger()}");

		// Use it again and verify we get the same answer.
		DiversifierIndex index2 = index;
		UnifiedAddress diversified2 = account.GetDiversifiedAddress(ref index2);

		Assert.Equal(index, index2);
		Assert.Equal(diversified, diversified2);
	}

	[Test]
	public void TryGetDiversifierIndex_SaplingReceiver()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));
		DiversifierIndex expectedIndex = 50;
		UnifiedAddress diversified = account.GetDiversifiedAddress(ref expectedIndex);

		Assert.True(account.TryGetDiversifierIndex(new SaplingAddress(diversified.GetPoolReceiver<SaplingReceiver>()!.Value, diversified.Network), out DiversifierIndex? actualIndex));
		Assert.Equal(expectedIndex, actualIndex);
	}

	[Test]
	public void TryGetDiversifierIndex_OrchardReceiver()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));
		DiversifierIndex expectedIndex = 50;
		UnifiedAddress diversified = account.GetDiversifiedAddress(ref expectedIndex);

		Assert.True(account.TryGetDiversifierIndex(new OrchardAddress(diversified.GetPoolReceiver<OrchardReceiver>()!.Value, diversified.Network), out DiversifierIndex? actualIndex));
		Assert.Equal(expectedIndex, actualIndex);
	}

	[Test]
	public void TryGetDiversifierIndex_DualReceiverMatch()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));
		DiversifierIndex expectedIndex = 50;
		UnifiedAddress diversified = account.GetDiversifiedAddress(ref expectedIndex);

		Assert.True(account.TryGetDiversifierIndex(diversified, out DiversifierIndex? actualIndex));
		Assert.Equal(expectedIndex, actualIndex);
	}

	[Test]
	public void TryGetDiversifierIndex_DualReceiverMismatch()
	{
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));

		DiversifierIndex expectedIndex1 = 50;
		UnifiedAddress diversified1 = account.GetDiversifiedAddress(ref expectedIndex1);

		DiversifierIndex expectedIndex2 = 150;
		UnifiedAddress diversified2 = account.GetDiversifiedAddress(ref expectedIndex2);

		UnifiedAddress mixedUA = UnifiedAddress.Create(
			new SaplingAddress(diversified1.GetPoolReceiver<SaplingReceiver>()!.Value, diversified1.Network),
			new OrchardAddress(diversified2.GetPoolReceiver<OrchardReceiver>()!.Value, diversified2.Network));

		Assert.False(account.TryGetDiversifierIndex(mixedUA, out DiversifierIndex? actualIndex));
		Assert.Null(actualIndex);
	}

	[Test]
	public void TryGetTransparentIndex_NoMatch()
	{
		ZcashAccount account = new(Zip32);

		Assert.False(account.TryGetTransparentIndex((TransparentAddress)ZcashAddress.Decode(ValidTransparentP2PKHAddress), out Bip44MultiAccountHD.Change? change, out uint? index));
		Assert.Null(change);
		Assert.Null(index);
	}

	[Test]
	public void TryGetTransparentIndex_MatchWithinMax()
	{
		ZcashAccount account = new(Zip32);
		TransparentAddress tAddr = account.GetTransparentAddress(5);

		Assert.True(account.TryGetTransparentIndex(tAddr, out Bip44MultiAccountHD.Change? change, out uint? index));
		Assert.Equal(Bip44MultiAccountHD.Change.ReceivingAddressChain, change);
		Assert.Equal(5u, index);
	}

	[Test]
	public void TryGetTransparentIndex_MatchBeyondMaxWithinGap()
	{
		ZcashAccount account = new(Zip32);
		TransparentAddress tAddr = account.GetTransparentAddress(5);
		account.MaxTransparentAddressIndex = 0;

		Assert.True(account.TryGetTransparentIndex(tAddr, out Bip44MultiAccountHD.Change? change, out uint? index));
		Assert.Equal(Bip44MultiAccountHD.Change.ReceivingAddressChain, change);
		Assert.Equal(5u, index);
	}

	[Test]
	public void TryGetTransparentIndex_MatchBeyondMaxAndGap()
	{
		ZcashAccount account = new(Zip32);
		TransparentAddress tAddr = account.GetTransparentAddress(Bip44MultiAccountHD.RecommendedAddressGapLimit + 100);
		account.MaxTransparentAddressIndex = 0;

		Assert.False(account.TryGetTransparentIndex(tAddr, out Bip44MultiAccountHD.Change? change, out uint? index));
		Assert.Null(change);
		Assert.Null(index);
	}

	/// <summary>
	/// Verifies that for an account with a sapling key that doesn't produce a valid diversifier at index 0,
	/// the default UA uses the same index for all receivers, as required by ZIP-316.
	/// </summary>
	[Test]
	public void DefaultAddress_WithInvalidSaplingKeyAt0_HasConsistentIndexes()
	{
		// The particular mnemonic used here has a sapling key that doesn't produce a valid diversifier at index 0.
		ZcashAccount account = new(new Zip32HDWallet(Mnemonic, ZcashNetwork.MainNet));
		UnifiedAddressTests.AssertAddressIndex(account, new DiversifierIndex(3), account.DefaultAddress);
	}

	[Test]
	public void TryGetDiversifierIndex_TransparentReceiverOnly()
	{
		Assert.False(this.DefaultAccount.TryGetDiversifierIndex(this.DefaultAccount.IncomingViewing.Transparent!.DefaultAddress, out _));
	}

	[Test]
	public void GetTransparentAddress()
	{
		Assert.Equal<uint?>(0, this.DefaultAccount.MaxTransparentAddressIndex);
		HashSet<TransparentAddress> tAddrs = new();
		for (uint i = 0; i < 5; i++)
		{
			tAddrs.Add(this.DefaultAccount.GetTransparentAddress(i));

			// This should have automatically updated the tracking property.
			Assert.Equal(i, this.DefaultAccount.MaxTransparentAddressIndex);
		}

		// Verify that 5 unique addresses were generated.
		Assert.Equal(5, tAddrs.Count);
	}

	[Test]
	public void GetTransparentAddress_WithoutTransparentKey()
	{
		Assert.True(ZcashAccount.TryImportAccount(this.DefaultAccount.Spending!.Orchard!.TextEncoding, out ZcashAccount? account));
		Assert.Null(account.MaxTransparentAddressIndex);
		Assert.Throws<InvalidOperationException>(() => account.GetTransparentAddress());
	}

	[Test]
	public void AddressSendsToThisAccount_Unified()
	{
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.DefaultAddress));
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.GetDiversifiedAddress()));
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(this.AlternateAccount.DefaultAddress));
	}

	[Test]
	public void AddressSendsToThisAccount_Sapling()
	{
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.IncomingViewing.Sapling!.DefaultAddress));
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(this.AlternateAccount.IncomingViewing.Sapling!.DefaultAddress));
	}

	/// <summary>
	/// Verifies that a compound unified address with receivers both inside and outside the account
	/// is recognized as an unfriendly address.
	/// </summary>
	[Test]
	public void AddressSendsToThisAccount_HijackerDefense()
	{
		// Craft a UA that has a receiver in this account and outside this account.
		// An attacker might craft such an address to fool the owner of an account into believing
		// that this is a safe address to use and share, when in fact depending on which pool receiver is used,
		// ZEC sent to it might in fact go to the attacker instead of the victim.
		ZcashAddress unfriendly = UnifiedAddress.Create(
			this.DefaultAccount.IncomingViewing.Orchard!.DefaultAddress,
			this.AlternateAccount.IncomingViewing.Sapling!.DefaultAddress);
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(unfriendly));
	}

	[Test]
	public void AddressSendsToThisAccount_UnknownReceiver()
	{
		ZcashAddress orchardOnly = ZcashAddress.Decode("tutest1rmf46um0sczeuw2pmyll82595gr8eq9x7k8kp74f6lyt64aayx52xs4duwulrdhw398m4k2k3ya7ac8r6tqlwm88m6n5u9k7cuuzwxut");
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(orchardOnly));

		ZcashAddress withUnknownReceiver = ZcashAddress.Decode("tutest1pufnqkpncg5d64r9rdncfdmex8sgz3d9yt0dzsj6qsupjrxk3kjs2682u9a85m944fvkg4kv5lmqv2je7jqfz7yuaqnwennxxvj0jn3d0v89dqlt");
		Assert.Equal(orchardOnly.GetPoolReceiver<OrchardReceiver>(), withUnknownReceiver.GetPoolReceiver<OrchardReceiver>());
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(withUnknownReceiver));

		ZcashAddress revision0OrchardOnly = ZcashAddress.Decode("utest18348xsj6f7k5npt8gp65g505vzfvqcaydm7xme686g32vjshtqy7kzu5rfxvhy5nh7pn3fl9f6544vfzjrfsy63gg4ketver65gt6wxv");
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(revision0OrchardOnly));

		ZcashAddress revision0WithUnknownReceiver = ZcashAddress.Decode("utest1rdzp4cfk7nteeuuta5xe9p8thxcljtxmhknlvnqp2mhx2k5re2z9kdvmsszxfx49e9v56ycxwf8u40tvj3av8jyenjjekaz4vku2hcnp8mdqcjpgcs");
		Assert.Equal(revision0OrchardOnly.GetPoolReceiver<OrchardReceiver>(), revision0WithUnknownReceiver.GetPoolReceiver<OrchardReceiver>());
		Assert.IsNotType<OrchardAddress>(revision0WithUnknownReceiver);
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(revision0WithUnknownReceiver));

		ZcashAddress withOptionalMetadata = ZcashAddress.Decode("tutest1tww0ydypt7alvkhl57t7r0xvvk6fhexf4c99wq6jx03muy6kszuxymmm8pmd4dyaz5tgrgralnm3c0a6r00vs6lm5pzmglq2xnws29ggvlv8m");
		Assert.Equal(orchardOnly.GetPoolReceiver<OrchardReceiver>(), withOptionalMetadata.GetPoolReceiver<OrchardReceiver>());
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(withOptionalMetadata));

		ZcashAddress withHighUnknownReceiver = ZcashAddress.Decode("tutest1hn5680h7q7r760l222ufqy5r4g8s0gw6prmmzc8cgl6vt4ggkym7dmz3fajr93vf8pd9r53j07jne97d6lqvrjauuwmess8fmpwrswk0ks2lcqucag3feug347n58utuw64jvkfa2cgywg");
		Assert.Equal(orchardOnly.GetPoolReceiver<OrchardReceiver>(), withHighUnknownReceiver.GetPoolReceiver<OrchardReceiver>());
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(withHighUnknownReceiver));

		ZcashAddress withCompactSizeUnknownReceiver = ZcashAddress.Decode("tutest14f77lkzgtckdg6z8uw0yc9l7zu20xevtxxusaagdky6agqx0t7kwjnpykyr569vh9l34f9ezqqyr7c2ql87gt3x02rqjm265qexfnym4mndmprlfcsjjjkwas3pgzutnvv9kllrdwmksjz6guk");
		Assert.Equal(orchardOnly.GetPoolReceiver<OrchardReceiver>(), withCompactSizeUnknownReceiver.GetPoolReceiver<OrchardReceiver>());
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(withCompactSizeUnknownReceiver));

		ZcashAddress withExperimentalUnknownReceiver = ZcashAddress.Decode("tutest1l7y9gz0k6jxtgw0sdfcw4mjvwftpr40exqr0w744kxfgsnatpjkm7nxu2qlhuptkvz4mzsznrrl0gaf3hzqzqndx86gtele8gequr5jsfd8jyacwkrg9rthk9rn7j2zze4gezmmjk9qftf");
		Assert.Equal(orchardOnly.GetPoolReceiver<OrchardReceiver>(), withExperimentalUnknownReceiver.GetPoolReceiver<OrchardReceiver>());
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(withExperimentalUnknownReceiver));

		ZcashAddress unknownOnly = ZcashAddress.Decode("tu1m62k3rtl3q9rlffx7zcyawcsuggz5updyxfv7qjd0phn9tp97erx2zfw2dnup7zx2fh04uyqtsths09jrnxvrt");
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(unknownOnly));

		ZcashAddress withUnknownFdReceiver = ZcashAddress.Decode("tu157tpr80x9tgx6emfffwsvvae0x9q4nct6aw65frm7x5e56zn8xzklvcvp6xld95l34szs5jcy4wy76d6kadqgslpazhv87wxpypqfkdacxctjl4vy5539nxrpddz38xgcjyvf238mr7gw6qsrnnaay2x8yuq7vcq2j");
		Assert.False(this.DefaultAccount.AddressSendsToThisAccount(withUnknownFdReceiver));
	}

	[Test]
	public void AddressSendsToThisAccount_Internal()
	{
		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.FullViewing!.Internal.Orchard!.IncomingViewingKey.DefaultAddress, out bool? isInternalAddress));
		Assert.True(isInternalAddress);

		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.FullViewing!.Internal.Sapling!.IncomingViewingKey.DefaultAddress, out isInternalAddress));
		Assert.True(isInternalAddress);

		Assert.True(this.DefaultAccount.AddressSendsToThisAccount(this.DefaultAccount.IncomingViewing.Orchard!.DefaultAddress, out isInternalAddress));
		Assert.False(isInternalAddress);
	}

	[Test]
	public void FullViewingAccount()
	{
		ZcashAccount fullViewAccount = new(this.DefaultAccount.FullViewing!.UnifiedKey);

		Assert.Null(fullViewAccount.HDDerivation);

		Assert.Null(fullViewAccount.Spending);
		Assert.NotNull(fullViewAccount.FullViewing?.Transparent);
		Assert.NotNull(fullViewAccount.FullViewing?.Sapling);
		Assert.NotNull(fullViewAccount.FullViewing?.Orchard);
		Assert.Equal(this.DefaultAccount.FullViewing!.UnifiedKey, fullViewAccount.FullViewing?.UnifiedKey);
	}

	[Test]
	public void IncomingViewingAccount()
	{
		ZcashAccount incomingViewAccount = new(this.DefaultAccount.IncomingViewing.UnifiedKey);

		Assert.Null(incomingViewAccount.Spending);
		Assert.Null(incomingViewAccount.FullViewing);
		Assert.NotNull(incomingViewAccount.IncomingViewing?.Transparent);
		Assert.NotNull(incomingViewAccount.IncomingViewing?.Sapling);
		Assert.NotNull(incomingViewAccount.IncomingViewing?.Orchard);
		Assert.Equal(this.DefaultAccount.IncomingViewing!.UnifiedKey, incomingViewAccount.IncomingViewing?.UnifiedKey);
	}

	[Test]
	public void HasDiversifiableKeys()
	{
		// Default account has diversifiable keys.
		Assert.True(this.DefaultAccount.HasDiversifiableKeys);

		// Orchard only accounts have diversifiable keys.
		Assert.True(new ZcashAccount(UnifiedViewingKey.Incoming.Create(this.DefaultAccount.IncomingViewing.Orchard!)).HasDiversifiableKeys);

		// Sapling only accounts have diversifiable keys.
		Assert.True(new ZcashAccount(UnifiedViewingKey.Incoming.Create(this.DefaultAccount.IncomingViewing.Sapling!)).HasDiversifiableKeys);

		// Transparent only accounts have no diversifiable keys.
		Assert.False(new ZcashAccount(UnifiedViewingKey.Incoming.Create(this.DefaultAccount.IncomingViewing.Transparent!)).HasDiversifiableKeys);
	}

	[Test]
	public void TryImportAccount_InvalidKey()
	{
		Assert.False(ZcashAccount.TryImportAccount("abc", out ZcashAccount? account));
		Assert.Null(account);
	}

	[Test]
	public void TryImportAccount_Spending_Orchard()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.Spending!.Orchard!.TextEncoding);
		Assert.NotNull(account);

		Assert.NotNull(account.Spending);
		Assert.NotNull(account.Spending.Orchard);
		Assert.Null(account.Spending.Sapling);
		Assert.Null(account.Spending.Transparent);

		Assert.NotNull(account.FullViewing);
		Assert.NotNull(account.FullViewing.Orchard);

		Assert.NotNull(account.IncomingViewing.Orchard);
	}

	[Test]
	public void TryImportAccount_Spending_Sapling()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.Spending!.Sapling!.TextEncoding);
		Assert.NotNull(account);

		Assert.NotNull(account.Spending);
		Assert.Null(account.Spending.Orchard);
		Assert.NotNull(account.Spending.Sapling);
		Assert.Null(account.Spending.Transparent);

		Assert.NotNull(account.FullViewing);
		Assert.NotNull(account.FullViewing.Sapling);

		Assert.NotNull(account.IncomingViewing.Sapling);
	}

	[Test]
	public void TryImportAccount_UVK()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.FullViewing!.UnifiedKey.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.NotNull(account.FullViewing);
		Assert.NotNull(account.FullViewing.Transparent);
		Assert.NotNull(account.FullViewing.Sapling);
		Assert.NotNull(account.FullViewing.Orchard);

		Assert.NotNull(account.IncomingViewing);
		Assert.NotNull(account.IncomingViewing.Transparent);
		Assert.NotNull(account.IncomingViewing.Sapling);
		Assert.NotNull(account.IncomingViewing.Orchard);
	}

	[Test]
	public void TryImportAccount_FullViewing_Orchard()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.FullViewing!.Orchard!.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.NotNull(account.FullViewing);
		Assert.NotNull(account.FullViewing.Orchard);
		Assert.Null(account.FullViewing.Transparent);
		Assert.Null(account.FullViewing.Sapling);

		Assert.NotNull(account.IncomingViewing);
		Assert.NotNull(account.IncomingViewing.Orchard);
		Assert.Null(account.IncomingViewing.Transparent);
		Assert.Null(account.IncomingViewing.Sapling);
	}

	[Test]
	public void TryImportAccount_ExtendedFullViewing_Sapling()
	{
		ZcashAccount account = this.ImportAccount(Zip32.CreateSaplingAccount(0).ExtendedFullViewingKey.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.NotNull(account.FullViewing);
		Assert.Null(account.FullViewing.Orchard);
		Assert.NotNull(account.FullViewing.Sapling);
		Assert.Null(account.FullViewing.Transparent);

		Assert.NotNull(account.IncomingViewing);
		Assert.Null(account.IncomingViewing.Orchard);
		Assert.NotNull(account.IncomingViewing.Sapling);
		Assert.Null(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_FullViewing_Sapling()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.FullViewing!.Sapling!.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.NotNull(account.FullViewing);
		Assert.Null(account.FullViewing.Orchard);
		Assert.NotNull(account.FullViewing.Sapling);
		Assert.Null(account.FullViewing.Transparent);

		Assert.NotNull(account.IncomingViewing);
		Assert.Null(account.IncomingViewing.Orchard);
		Assert.NotNull(account.IncomingViewing.Sapling);
		Assert.Null(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_Spending_Transparent()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.Spending!.Transparent!.TextEncoding);
		Assert.NotNull(account);

		Assert.NotNull(account.Spending);
		Assert.Null(account.Spending.Orchard);
		Assert.Null(account.Spending.Sapling);
		Assert.NotNull(account.Spending.Transparent);

		Assert.NotNull(account.FullViewing);
		Assert.Null(account.FullViewing.Orchard);
		Assert.Null(account.FullViewing.Sapling);
		Assert.NotNull(account.FullViewing.Transparent);

		Assert.NotNull(account.IncomingViewing);
		Assert.Null(account.IncomingViewing.Orchard);
		Assert.Null(account.IncomingViewing.Sapling);
		Assert.NotNull(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_FullViewing_Transparent()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.FullViewing!.Transparent!.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.NotNull(account.FullViewing);
		Assert.Null(account.FullViewing.Orchard);
		Assert.Null(account.FullViewing.Sapling);
		Assert.NotNull(account.FullViewing.Transparent);

		Assert.NotNull(account.IncomingViewing);
		Assert.Null(account.IncomingViewing.Orchard);
		Assert.Null(account.IncomingViewing.Sapling);
		Assert.NotNull(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_IncomingViewing_Orchard()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.IncomingViewing.Orchard!.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.Null(account.FullViewing);

		Assert.NotNull(account.IncomingViewing);
		Assert.NotNull(account.IncomingViewing.Orchard);
		Assert.Null(account.IncomingViewing.Sapling);
		Assert.Null(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_IncomingViewing_Sapling()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.IncomingViewing.Sapling!.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);

		Assert.Null(account.FullViewing);

		Assert.NotNull(account.IncomingViewing);
		Assert.Null(account.IncomingViewing.Orchard);
		Assert.NotNull(account.IncomingViewing.Sapling);
		Assert.Null(account.IncomingViewing.Transparent);
	}

	[Test]
	public void TryImportAccount_IncomingViewing_Unified()
	{
		ZcashAccount account = this.ImportAccount(this.DefaultAccount.IncomingViewing.UnifiedKey.TextEncoding);
		Assert.NotNull(account);

		Assert.Null(account.Spending);
		Assert.Null(account.FullViewing);

		Assert.NotNull(account.IncomingViewing);
		Assert.NotNull(account.IncomingViewing.Orchard);
		Assert.NotNull(account.IncomingViewing.Sapling);
		Assert.NotNull(account.IncomingViewing.Transparent);

		// Use UnifiedViewingKey.Equals (not Assert.Equal) so transparent elements compare by
		// cryptographic material. Assert.Equal would enumerate the UVK and use ExtendedViewingKey
		// equality, which fails on BIP32 metadata that the UIVK encoding does not preserve.
		Assert.True(this.DefaultAccount.IncomingViewing.UnifiedKey.Equals(account.IncomingViewing.UnifiedKey));
		Assert.Equal(this.DefaultAccount.IncomingViewing.Orchard, account.IncomingViewing.Orchard);
		Assert.Equal(this.DefaultAccount.IncomingViewing.Sapling, account.IncomingViewing.Sapling);
		Assert.Equal(
			this.DefaultAccount.IncomingViewing.Transparent!.DefaultAddress,
			account.IncomingViewing.Transparent.DefaultAddress);
		Assert.True(this.DefaultAccount.IncomingViewing.Transparent.ChainCode.Equals(account.IncomingViewing.Transparent.ChainCode));
	}

	private ZcashAccount ImportAccount(string encoded)
	{
		this.logger.WriteLine(encoded);
		Assert.True(ZcashAccount.TryImportAccount(encoded, out ZcashAccount? account));
		return account;
	}
}
