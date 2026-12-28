// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Numerics;

namespace Nerdbank.Zcash;

/// <summary>
/// A <see href="https://zips.z.cash/zip-0316">unified Zcash address</see>.
/// </summary>
/// <remarks>
/// <para>
/// Per <see href="https://zips.z.cash/zip-0316#requirements-for-both-unified-addresses-and-unified-viewing-keys">ZIP-316</see>,
/// any abbreviation of this address for UI purposes MUST include at least the first 20 characters.
/// </para>
/// </remarks>
public abstract class UnifiedAddress : ZcashAddress
{
	/// <summary>
	/// Initializes a new instance of the <see cref="UnifiedAddress"/> class.
	/// </summary>
	/// <param name="address"><inheritdoc cref="ZcashAddress(string)" path="/param"/></param>
	/// <param name="revision">The ZIP-316 revision number to which this particular unified address adheres.</param>
	protected UnifiedAddress(string address, int revision)
		: base(address)
	{
		this.Revision = revision;
	}

	/// <summary>
	/// Gets the ZIP-316 revision number to which this particular unified address adheres.
	/// </summary>
	public int Revision { get; }

	/// <summary>
	/// Gets the metadata associated with this address.
	/// </summary>
	public UnifiedEncodingMetadata Metadata { get; protected init; } = UnifiedEncodingMetadata.Default;

	/// <inheritdoc/>
	public override ZcashNetwork Network => this.Receivers[0].Network;

	/// <summary>
	/// Gets the recognized receivers for this address, in order of preference.
	/// </summary>
	/// <remarks>
	/// <para>An <see cref="OrchardAddress"/> will produce only itself.</para>
	/// <para>The list may be empty when the address contains only unrecognized receivers.</para>
	/// </remarks>
	public abstract IReadOnlyList<ZcashAddress> Receivers { get; }

	/// <summary>
	/// Gets a value indicating whether this address contains a receiver whose typecode is not recognized.
	/// </summary>
	internal virtual bool HasUnrecognizedReceiver => false;

	/// <summary>
	/// Gets the unrecognized receivers retained from the original encoding.
	/// </summary>
	internal virtual IReadOnlyList<UnrecognizedReceiver> UnrecognizedReceivers => Array.Empty<UnrecognizedReceiver>();

	/// <summary>
	/// Gets a value indicating whether the original encoding contained optional metadata that decoding ignored.
	/// </summary>
	internal virtual bool HasIgnoredMetadata => false;

	/// <inheritdoc cref="Create(IReadOnlyCollection{ZcashAddress})"/>
	public static UnifiedAddress Create(params ZcashAddress[] receivers) => Create((IReadOnlyCollection<ZcashAddress>)receivers);

	/// <inheritdoc cref="TryCreate(ref DiversifierIndex, IEnumerable{IIncomingViewingKey}, UnifiedEncodingMetadata, out UnifiedAddress?)"/>
	public static bool TryCreate(ref DiversifierIndex startingDiversiferIndex, IEnumerable<IIncomingViewingKey> keys, [NotNullWhen(true)] out UnifiedAddress? address)
		=> TryCreate(ref startingDiversiferIndex, keys, UnifiedEncodingMetadata.Default, minimumRevision: 0, out address);

	/// <inheritdoc cref="TryCreate(ref DiversifierIndex, IEnumerable{IIncomingViewingKey}, UnifiedEncodingMetadata, int, out UnifiedAddress?)"/>
	public static bool TryCreate(ref DiversifierIndex startingDiversiferIndex, IEnumerable<IIncomingViewingKey> keys, UnifiedEncodingMetadata metadata, [NotNullWhen(true)] out UnifiedAddress? address)
		=> TryCreate(ref startingDiversiferIndex, keys, metadata, minimumRevision: 0, out address);

	/// <inheritdoc cref="Create(IReadOnlyCollection{ZcashAddress}, UnifiedEncodingMetadata)"/>
	public static UnifiedAddress Create(IReadOnlyCollection<ZcashAddress> receivers) => Create(receivers, UnifiedEncodingMetadata.Default);

	/// <inheritdoc cref="Create(IReadOnlyCollection{ZcashAddress}, UnifiedEncodingMetadata, int)"/>
	public static UnifiedAddress Create(IReadOnlyCollection<ZcashAddress> receivers, UnifiedEncodingMetadata metadata) => Create(receivers, metadata, 0);

	/// <summary>
	/// Gets a copy of this address with the specified metadata.
	/// </summary>
	/// <param name="metadata">The new set of metadata to apply to the address. This will replace all metadata previously in the address.</param>
	/// <returns>The address with <paramref name="metadata"/> applied.</returns>
	/// <exception cref="InvalidOperationException">
	/// Thrown when this address contains a post-quantum receiver together with a receiver that producers may not re-encode.
	/// </exception>
	public UnifiedAddress WithMetadata(UnifiedEncodingMetadata metadata)
	{
		Requires.NotNull(metadata);

		if (metadata == this.Metadata && !this.HasIgnoredMetadata)
		{
			return this;
		}

		if (this.HasUnrecognizedReceiver)
		{
			return ReplaceMetadataPreservingUnrecognizedReceivers(this, metadata);
		}

		return Create(this.Receivers, metadata, this.Revision);
	}

	/// <summary>
	/// Creates a unified address from a list of address sources.
	/// </summary>
	/// <param name="startingDiversiferIndex">The diversifier index from which to start the search for an index that is compatible with all address sources.</param>
	/// <param name="keys">The keys to use to build the receivers for the unified address.</param>
	/// <param name="metadata">The metadata to include in the address.</param>
	/// <param name="minimumRevision">The desired revision for the resulting address.</param>
	/// <param name="address">Receives the unified address, if one could be created.</param>
	/// <returns>A value indicating whether the address was successfully created.</returns>
	/// <remarks>
	/// Per <see href="https://github.com/zcash/zips/blob/fee271c03da36836c58e649d9674fa430e343810/zip-0316.rst#L690-L692">ZIP-316</see>, a unified address
	/// should only be created with receivers that all agree on the diversifier index.
	/// This method automates construction of a compliant address.
	/// </remarks>
	internal static bool TryCreate(ref DiversifierIndex startingDiversiferIndex, IEnumerable<IIncomingViewingKey> keys, UnifiedEncodingMetadata metadata, int minimumRevision, [NotNullWhen(true)] out UnifiedAddress? address)
	{
		Requires.NotNull(keys);

		List<ZcashAddress> receivers = new();

		// Search for sapling first since it may need to adjust the diversifier.
		IIncomingViewingKey? saplingKey = null;
		foreach (IIncomingViewingKey key in keys)
		{
			IIncomingViewingKey ivk = (key as IFullViewingKey)?.IncomingViewingKey ?? key;

			if (ivk is Sapling.DiversifiableIncomingViewingKey sapling)
			{
				if (!sapling.TryCreateReceiver(ref startingDiversiferIndex, out SaplingReceiver? receiver))
				{
					// The diversifier index was so high that sapling had no more valid diversified addresses available.
					address = null;
					return false;
				}

				receivers.Add(new SaplingAddress(receiver.Value, sapling.Network));
				saplingKey = key;
				break;
			}
		}

		foreach (IIncomingViewingKey key in keys)
		{
			if (key == saplingKey)
			{
				// We already handled this one.
				continue;
			}

			IIncomingViewingKey ivk = (key as IFullViewingKey)?.IncomingViewingKey ?? key;

			if (ivk is Orchard.IncomingViewingKey orchard)
			{
				receivers.Add(new OrchardAddress(orchard.CreateReceiver(startingDiversiferIndex), orchard.Network));
			}
			else if (ivk is Zip32HDWallet.Transparent.ExtendedViewingKey transparent)
			{
				// Ensure that the diversifier isn't too high as it only has 31-bits available.
				BigInteger bigInt = startingDiversiferIndex.ToBigInteger();
				if (bigInt.GetBitLength() > 31)
				{
					address = null;
					return false;
				}

				receivers.Add(transparent.GetReceivingKey((uint)bigInt).DefaultAddress);
			}
			else
			{
				throw new NotSupportedException($"Unsupported key type found: {ivk.GetType()}");
			}
		}

		address = Create(receivers, metadata, minimumRevision);
		return true;
	}

	/// <summary>
	/// Creates a unified address from a list of receiver addresses.
	/// </summary>
	/// <param name="receivers">
	/// The receivers to build into the unified address.
	/// These will be sorted by preferred order before being encoded into the address.
	/// No more than one of each type of address is allowed.
	/// Sprout addresses are not allowed.
	/// </param>
	/// <param name="metadata">Metadata to embed into the address.</param>
	/// <param name="minimumRevision">The minimum revision to create.</param>
	/// <returns>A unified address that contains all the receivers.</returns>
	internal static UnifiedAddress Create(IReadOnlyCollection<ZcashAddress> receivers, UnifiedEncodingMetadata metadata, int minimumRevision)
	{
		Requires.NotNull(receivers);
		Requires.Argument(receivers.Count > 0, nameof(receivers), "Cannot create a unified address with no receivers.");
		Requires.NotNull(metadata);

		if (receivers.Count == 1 && receivers.Single() is UnifiedAddress existingUnifiedAddress)
		{
			if (existingUnifiedAddress.Metadata == metadata && existingUnifiedAddress.Revision >= minimumRevision && !existingUnifiedAddress.HasIgnoredMetadata)
			{
				// If the only receiver is a UA that already satisfies the requested revision, just return it.
				return existingUnifiedAddress;
			}

			if (existingUnifiedAddress.Metadata == metadata && existingUnifiedAddress.HasIgnoredMetadata && !IsRawReceiverAddress(existingUnifiedAddress))
			{
				// A compound address cannot be re-encoded as a raw receiver. Clear ignored metadata through WithMetadata.
				return existingUnifiedAddress.WithMetadata(metadata);
			}

			// Re-encoding a single-receiver address must keep that address's revision,
			// even when the requested metadata differs from the original.
			// Falling through with the caller's minimum revision would otherwise clear
			// metadata and downgrade a Revision 2 encoding to Revision 0.
			minimumRevision = Math.Max(minimumRevision, existingUnifiedAddress.Revision);
		}

		bool hasShieldedAddress = false;
		bool hasLegacyTransparentAddress = false;
		bool hasPqTransparentAddress = false;
		ZcashNetwork? network = null;
		foreach (ZcashAddress receiver in receivers)
		{
			if (receiver is UnifiedAddress { HasUnrecognizedReceiver: true })
			{
				throw new ArgumentException("Unified Addresses with unrecognized receivers cannot be specified as one receiver in another UA.");
			}

			byte typeCode;
			try
			{
				typeCode = receiver.UnifiedTypeCode;
			}
			catch (NotSupportedException ex)
			{
				throw new ArgumentException("Unified Addresses with multiple receivers cannot be specified as one receiver in another UA.", ex);
			}

			hasShieldedAddress |= receiver.HasShieldedReceiver;

			if (typeCode == UnifiedTypeCodes.TransparentPqP2SH)
			{
				if (hasPqTransparentAddress)
				{
					throw new ArgumentException("Unified Addresses may carry at most one post-quantum transparent receiver.");
				}

				hasPqTransparentAddress = true;
			}
			else if (receiver is TransparentAddress || typeCode is UnifiedTypeCodes.TransparentP2PKH or UnifiedTypeCodes.TransparentP2SH)
			{
				if (hasLegacyTransparentAddress)
				{
					throw new ArgumentException("Unified Addresses may carry at most one transparent address.");
				}

				hasLegacyTransparentAddress = true;
			}

			if (network is null)
			{
				network = receiver.Network;
			}
			else if (network != receiver.Network)
			{
				throw new ArgumentException(Strings.MixingNetworksInUANotAllowed, nameof(receivers));
			}
		}

		if (hasPqTransparentAddress && (hasLegacyTransparentAddress || receivers.Any(r => r.UnifiedTypeCode == UnifiedTypeCodes.Sapling)))
		{
			throw new ArgumentException(Strings.PqReceiverCombinationNotAllowed, nameof(receivers));
		}

		// ZIP-316 Revision 1 is withdrawn. Addresses that cannot be Revision 0
		// (MUST-understand metadata, transparent-only, or PQ receivers) are encoded as Revision 2.
		int revision = hasPqTransparentAddress || metadata.HasMustUnderstandMetadata || !hasShieldedAddress
			? Math.Max(minimumRevision, 2)
			: minimumRevision;
		if (revision == 1)
		{
			revision = 2;
		}

		string humanReadablePart = GetHumanReadablePart(network!.Value, revision, hasPqTransparentAddress || hasLegacyTransparentAddress);

		string unifiedChars = UnifiedEncoding.Encode(humanReadablePart, receivers.Cast<IUnifiedEncodingElement>(), metadata);

		if (receivers.Count == 1 && hasPqTransparentAddress && metadata == UnifiedEncodingMetadata.Default)
		{
			TransparentPqReceiver pqReceiver = receivers.Single().GetPoolReceiver<TransparentPqReceiver>() ?? throw new ArgumentException(Strings.PqReceiverCombinationNotAllowed, nameof(receivers));
			return new TransparentPqAddress(unifiedChars, pqReceiver, network!.Value) { Metadata = metadata };
		}

		return new CompoundUnifiedAddress(unifiedChars, new(GetReceiversInPreferredOrder(receivers)), revision, network!.Value)
		{
			Metadata = metadata,
		};
	}

	/// <inheritdoc cref="ZcashAddress.TryDecode(string, out DecodeError?, out string?, out ZcashAddress?)" />
	internal static bool TryParse(string address, [NotNullWhen(false)] out DecodeError? errorCode, [NotNullWhen(false)] out string? errorMessage, [NotNullWhen(true)] out UnifiedAddress? result)
	{
		if (!UnifiedEncoding.TryDecode(address, out string? humanReadablePart, out IReadOnlyList<UnifiedEncoding.UnknownElement>? elements, out errorCode, out errorMessage))
		{
			result = null;
			return false;
		}

		ZcashNetwork network;
		int revision;
		switch (humanReadablePart)
		{
			case HumanReadablePart.R0.MainNet:
				network = ZcashNetwork.MainNet;
				revision = 0;
				break;
			case HumanReadablePart.R0.TestNet:
				network = ZcashNetwork.TestNet;
				revision = 0;
				break;
			case HumanReadablePart.R1.MainNet:
				network = ZcashNetwork.MainNet;
				revision = 1;
				break;
			case HumanReadablePart.R1.TestNet:
				network = ZcashNetwork.TestNet;
				revision = 1;
				break;
			case HumanReadablePart.R2.Shielded.MainNet:
			case HumanReadablePart.R2.Transparent.MainNet:
				network = ZcashNetwork.MainNet;
				revision = 2;
				break;
			case HumanReadablePart.R2.Shielded.TestNet:
			case HumanReadablePart.R2.Transparent.TestNet:
				network = ZcashNetwork.TestNet;
				revision = 2;
				break;
			default:
				errorCode = DecodeError.UnrecognizedHRP;
				errorMessage = Strings.UnrecognizedAddress;
				result = null;
				return false;
		}

		bool shieldedOnlyPrefix = humanReadablePart is HumanReadablePart.R2.Shielded.MainNet or HumanReadablePart.R2.Shielded.TestNet;

		// Walk over each receiver.
		List<ZcashAddress> receiverAddresses = new(elements.Count);
		UnifiedEncodingMetadata metadata = UnifiedEncodingMetadata.Default;
		HashSet<uint> seenTypeCodes = new();
		uint? previousTypeCode = null;
		bool hasShieldedReceiver = false;
		bool hasRecognizedTransparentReceiver = false;
		bool hasPqReceiver = false;
		bool hasP2pkhReceiver = false;
		bool hasP2shReceiver = false;
		bool hasLegacyTransparentOrSapling = false;
		bool hasUnrecognizedReceiver = false;
		bool hasIgnoredMetadata = false;
		List<UnrecognizedReceiver> unrecognizedReceivers = new();
		foreach (UnifiedEncoding.UnknownElement element in elements)
		{
			if (!seenTypeCodes.Add(element.UnifiedTypeCode))
			{
				errorCode = DecodeError.Other;
				errorMessage = Strings.DuplicateUnifiedTypeCode;
				result = null;
				return false;
			}

			if (previousTypeCode is uint previous && element.UnifiedTypeCode < previous)
			{
				errorCode = DecodeError.Other;
				errorMessage = Strings.UnifiedTypeCodesOutOfOrder;
				result = null;
				return false;
			}

			previousTypeCode = element.UnifiedTypeCode;

			switch (element.UnifiedTypeCode)
			{
				case UnifiedTypeCodes.TransparentP2PKH:
					if (!TryValidateReceiverLength(element.Content.Length, TransparentP2PKHReceiver.Length, out errorCode, out errorMessage))
					{
						result = null;
						return false;
					}

					receiverAddresses.Add(new TransparentP2PKHAddress(new TransparentP2PKHReceiver(element.Content.Span), network));
					hasRecognizedTransparentReceiver = true;
					hasP2pkhReceiver = true;
					hasLegacyTransparentOrSapling = true;
					break;
				case UnifiedTypeCodes.TransparentP2SH:
					if (!TryValidateReceiverLength(element.Content.Length, TransparentP2SHReceiver.Length, out errorCode, out errorMessage))
					{
						result = null;
						return false;
					}

					receiverAddresses.Add(new TransparentP2SHAddress(new TransparentP2SHReceiver(element.Content.Span), network));
					hasRecognizedTransparentReceiver = true;
					hasP2shReceiver = true;
					hasLegacyTransparentOrSapling = true;
					break;
				case UnifiedTypeCodes.Sapling:
					if (!TryValidateReceiverLength(element.Content.Length, SaplingReceiver.Length, out errorCode, out errorMessage))
					{
						result = null;
						return false;
					}

					receiverAddresses.Add(new SaplingAddress(new SaplingReceiver(element.Content.Span), network));
					hasShieldedReceiver = true;
					hasLegacyTransparentOrSapling = true;
					break;
				case UnifiedTypeCodes.Orchard:
					if (!TryValidateReceiverLength(element.Content.Length, OrchardReceiver.Length, out errorCode, out errorMessage))
					{
						result = null;
						return false;
					}

					receiverAddresses.Add(new OrchardAddress(new OrchardReceiver(element.Content.Span), network));
					hasShieldedReceiver = true;
					break;
				case UnifiedTypeCodes.TransparentPqP2SH:
					if (element.Content.Length != TransparentPqReceiver.Length)
					{
						errorCode = DecodeError.UnexpectedLength;
						errorMessage = Strings.FormatPqReceiverInvalidLength(TransparentPqReceiver.Length);
						result = null;
						return false;
					}

					receiverAddresses.Add(new TransparentPqAddress(new TransparentPqReceiver(element.Content.Span), network));
					hasRecognizedTransparentReceiver = true;
					hasPqReceiver = true;
					break;
				case >= UnifiedTypeCodes.MustUnderstandTypeCodeStart and <= UnifiedTypeCodes.MustUnderstandTypeCodeEnd when revision == 0:
					errorCode = DecodeError.MustUnderstandMetadataNotAllowed;
					errorMessage = Strings.FormatMustUnderstandMetadataNotAllowedThisRevision(element.UnifiedTypeCode.ToString("x2"), revision);
					result = null;
					return false;
				case UnifiedTypeCodes.ExpirationByUnixTimeTypeCode:
					if (!UnifiedEncodingMetadata.TryDecodeExpirationTimeSeconds(element.Content.Span, out ulong expirationTimeSeconds))
					{
						errorCode = DecodeError.UnexpectedLength;
						errorMessage = SharedStrings.FormatUnexpectedLength(8, element.Content.Length);
						result = null;
						return false;
					}

					metadata = metadata with { ExpirationTimeSeconds = expirationTimeSeconds };
					break;
				case UnifiedTypeCodes.ExpirationByBlockHeightTypeCode:
					if (!UnifiedEncodingMetadata.TryDecodeExpirationHeight(element.Content.Span, out uint expirationHeight))
					{
						errorCode = DecodeError.UnexpectedLength;
						errorMessage = SharedStrings.FormatUnexpectedLength(4, element.Content.Length);
						result = null;
						return false;
					}

					metadata = metadata with { ExpirationHeight = expirationHeight };
					break;
				case >= UnifiedTypeCodes.MustUnderstandTypeCodeStart and <= UnifiedTypeCodes.MustUnderstandTypeCodeEnd:
					errorCode = DecodeError.UnrecognizedMustUnderstandMetadata;
					errorMessage = Strings.FormatUnrecognizedMustUnderstandMetadata(element.UnifiedTypeCode.ToString("x2"));
					result = null;
					return false;
				default:
					// ZIP-316 reserves 0xC0-0xFC for metadata. Any other unrecognized typecode is a receiver.
					if (element.UnifiedTypeCode < UnifiedTypeCodes.MetadataTypeCodeRange.Start.Value
						|| element.UnifiedTypeCode >= UnifiedTypeCodes.MetadataTypeCodeRange.End.Value)
					{
						hasUnrecognizedReceiver = true;
						unrecognizedReceivers.Add(new UnrecognizedReceiver(element.UnifiedTypeCode, element.Content));
					}
					else
					{
						// ZIP-316 requires consumers to ignore unknown optional metadata.
						hasIgnoredMetadata = true;
					}

					break;
			}
		}

		if (hasPqReceiver && hasLegacyTransparentOrSapling)
		{
			errorCode = DecodeError.Other;
			errorMessage = Strings.PqReceiverCombinationNotAllowed;
			result = null;
			return false;
		}

		if (hasP2pkhReceiver && hasP2shReceiver)
		{
			errorCode = DecodeError.Other;
			errorMessage = Strings.P2pkhAndP2shNotAllowed;
			result = null;
			return false;
		}

		if (shieldedOnlyPrefix && (hasRecognizedTransparentReceiver || hasPqReceiver))
		{
			errorCode = DecodeError.Other;
			errorMessage = Strings.TransparentReceiverNotAllowedInZuAddress;
			result = null;
			return false;
		}

		// ZIP-316 Revision 0 requires a shielded item. The pinned zcash_address crate treats
		// unrecognized receivers as non-transparent, so an unknown receiver satisfies that check.
		if (revision == 0 && !hasShieldedReceiver && !hasUnrecognizedReceiver)
		{
			errorCode = DecodeError.Other;
			errorMessage = Strings.UnifiedAddressRequiresShieldedReceiver;
			result = null;
			return false;
		}

		if (receiverAddresses.Count == 0 && !hasUnrecognizedReceiver)
		{
			errorCode = DecodeError.Other;
			errorMessage = Strings.UnrecognizedAddress;
			result = null;
			return false;
		}

		// If we parsed exactly one Orchard receiver from a Revision 0 address, just return it as its own address.
		errorCode = null;
		errorMessage = null;
		if (receiverAddresses.Count == 1 && !hasUnrecognizedReceiver && receiverAddresses[0] is OrchardAddress orchardAddr && orchardAddr.Metadata == metadata && revision == 0)
		{
			result = orchardAddr.WithMetadata(metadata);
		}
		else if (receiverAddresses.Count == 1 && !hasUnrecognizedReceiver && receiverAddresses[0] is TransparentPqAddress pqAddr && revision == 2)
		{
			result = metadata == UnifiedEncodingMetadata.Default
				? new TransparentPqAddress(address, pqAddr.GetPoolReceiver<TransparentPqReceiver>()!.Value, network, hasIgnoredMetadata)
				: new CompoundUnifiedAddress(address, new(GetReceiversInPreferredOrder(receiverAddresses)), revision, network, unrecognizedReceivers, hasIgnoredMetadata) { Metadata = metadata };
		}
		else
		{
			result = new CompoundUnifiedAddress(address, new(GetReceiversInPreferredOrder(receiverAddresses)), revision, network, unrecognizedReceivers, hasIgnoredMetadata) { Metadata = metadata };
		}

		return true;
	}

	/// <summary>
	/// Checks whether a given string looks like a Revision 2 transparent-including Unified Address.
	/// </summary>
	/// <param name="address">The address to test.</param>
	/// <returns><see langword="true" /> if the address is likely a <c>tu</c> Unified Address; otherwise <see langword="false" />.</returns>
	internal static bool LooksLikeRevision2TransparentAddress(ReadOnlySpan<char> address)
	{
		return StartsWithHrp(address, HumanReadablePart.R2.Transparent.MainNet) || StartsWithHrp(address, HumanReadablePart.R2.Transparent.TestNet);

		static bool StartsWithHrp(ReadOnlySpan<char> address, string hrp)
		{
			return address.Length > hrp.Length && address.StartsWith(hrp, StringComparison.OrdinalIgnoreCase) && address[hrp.Length] == '1';
		}
	}

	private static UnifiedAddress ReplaceMetadataPreservingUnrecognizedReceivers(UnifiedAddress address, UnifiedEncodingMetadata metadata)
	{
		if (!UnifiedEncoding.TryDecode(address.Address, out string? humanReadablePart, out IReadOnlyList<UnifiedEncoding.UnknownElement>? elements, out _, out string? errorMessage))
		{
			throw new InvalidOperationException(errorMessage);
		}

		List<(uint TypeCode, ReadOnlyMemory<byte> Data)> items = new();
		bool hasTransparentReceiver = false;
		bool hasUnrecognizedReceiver = false;
		foreach (UnifiedEncoding.UnknownElement element in elements)
		{
			if (!IsMetadataTypeCode(element.UnifiedTypeCode))
			{
				items.Add((element.UnifiedTypeCode, element.Content));
				hasTransparentReceiver |= element.UnifiedTypeCode is UnifiedTypeCodes.TransparentP2PKH or UnifiedTypeCodes.TransparentP2SH or UnifiedTypeCodes.TransparentPqP2SH;
				hasUnrecognizedReceiver |= !IsRecognizedReceiverTypeCode(element.UnifiedTypeCode);
			}
		}

		// ZIP-273 lets consumers ignore unrecognized receivers, but producers may emit a PQ
		// receiver only with an optional Orchard receiver. Reject re-encoding any other retained combination.
		bool hasPqReceiver = items.Exists(item => item.TypeCode == UnifiedTypeCodes.TransparentPqP2SH);
		if (hasPqReceiver && items.Exists(item => item.TypeCode is not UnifiedTypeCodes.TransparentPqP2SH and not UnifiedTypeCodes.Orchard))
		{
			throw new InvalidOperationException(Strings.PqReceiverCombinationNotAllowed);
		}

		foreach (IUnifiedEncodingElement metadataElement in metadata.GetElements())
		{
			byte[] data = new byte[metadataElement.UnifiedDataLength];
			int length = metadataElement.WriteUnifiedData(data);
			items.Add((metadataElement.UnifiedTypeCode, data.AsMemory(0, length)));
		}

		// ZIP-316 Revision 1 is withdrawn, and Revision 0 cannot carry MUST-understand metadata.
		// ZIP-273 producers that include a PQ receiver must emit Revision 2.
		// Re-encoding must promote those inputs while preserving every raw receiver item.
		int revision = address.Revision;
		if (revision < 2 && (revision == 1 || metadata.HasMustUnderstandMetadata || hasPqReceiver))
		{
			revision = 2;
		}

		// ZIP-316 producers must not emit `zu` for items whose on-chain privacy cannot be verified.
		// An unrecognized receiver may later prove transparent, so Revision 2 outputs on this path use `tu`.
		// Consumers still accept `zu` addresses that carry unrecognized receivers.
		bool requiresTransparentIncludingPrefix = hasTransparentReceiver || hasUnrecognizedReceiver;
		if (revision != address.Revision)
		{
			humanReadablePart = GetHumanReadablePart(address.Network, revision, requiresTransparentIncludingPrefix);
		}
		else if (revision == 2 && hasUnrecognizedReceiver)
		{
			humanReadablePart = GetHumanReadablePart(address.Network, revision, true);
		}

		string reencoded = UnifiedEncoding.EncodeItems(humanReadablePart, items);
		if (!TryParse(reencoded, out _, out errorMessage, out UnifiedAddress? result))
		{
			throw new InvalidOperationException(errorMessage);
		}

		return result;
	}

	private static string GetHumanReadablePart(ZcashNetwork network, int revision, bool hasTransparentReceiver)
	{
		return (network, revision, hasTransparentReceiver) switch
		{
			(ZcashNetwork.MainNet, 0, _) => HumanReadablePart.R0.MainNet,
			(ZcashNetwork.TestNet, 0, _) => HumanReadablePart.R0.TestNet,
			(ZcashNetwork.MainNet, 1, _) => HumanReadablePart.R1.MainNet,
			(ZcashNetwork.TestNet, 1, _) => HumanReadablePart.R1.TestNet,
			(ZcashNetwork.MainNet, 2, true) => HumanReadablePart.R2.Transparent.MainNet,
			(ZcashNetwork.TestNet, 2, true) => HumanReadablePart.R2.Transparent.TestNet,
			(ZcashNetwork.MainNet, 2, false) => HumanReadablePart.R2.Shielded.MainNet,
			(ZcashNetwork.TestNet, 2, false) => HumanReadablePart.R2.Shielded.TestNet,
			_ => throw new NotSupportedException(),
		};
	}

	private static bool IsMetadataTypeCode(uint typeCode)
	{
		return typeCode >= UnifiedTypeCodes.MetadataTypeCodeRange.Start.Value
			&& typeCode <= UnifiedTypeCodes.MustUnderstandTypeCodeEnd;
	}

	private static bool IsRecognizedReceiverTypeCode(uint typeCode)
	{
		return typeCode is UnifiedTypeCodes.TransparentP2PKH
			or UnifiedTypeCodes.TransparentP2SH
			or UnifiedTypeCodes.Sapling
			or UnifiedTypeCodes.Orchard
			or UnifiedTypeCodes.TransparentPqP2SH;
	}

	/// <summary>
	/// Returns whether <paramref name="address"/> can be encoded as a single raw Unified Address receiver.
	/// </summary>
	/// <param name="address">The address to inspect.</param>
	/// <returns><see langword="true"/> if the address exposes a raw receiver typecode; otherwise <see langword="false"/>.</returns>
	private static bool IsRawReceiverAddress(UnifiedAddress address)
	{
		try
		{
			_ = address.UnifiedTypeCode;
			return true;
		}
		catch (NotSupportedException)
		{
			return false;
		}
	}

	private static bool TryValidateReceiverLength(int actualLength, int expectedLength, [NotNullWhen(false)] out DecodeError? errorCode, [NotNullWhen(false)] out string? errorMessage)
	{
		if (actualLength != expectedLength)
		{
			errorCode = DecodeError.UnexpectedLength;
			errorMessage = SharedStrings.FormatUnexpectedLength(expectedLength, actualLength);
			return false;
		}

		errorCode = null;
		errorMessage = null;
		return true;
	}

	private static ReadOnlyCollection<ZcashAddress> GetReceiversInPreferredOrder(IReadOnlyCollection<ZcashAddress> addresses)
	{
		// ZIP-316 preference order is Orchard, Sapling, post-quantum transparent, then P2SH/P2PKH.
		// Encoding order is ascending typecode and is independent of this list.
		List<ZcashAddress> sortedAddresses = addresses.ToList();
		sortedAddresses.Sort((a, b) => GetPreferenceRank(a).CompareTo(GetPreferenceRank(b)));
		return new(sortedAddresses);
	}

	private static int GetPreferenceRank(ZcashAddress address) => address.UnifiedTypeCode switch
	{
		UnifiedTypeCodes.Orchard => 0,
		UnifiedTypeCodes.Sapling => 1,
		UnifiedTypeCodes.TransparentPqP2SH => 2,
		UnifiedTypeCodes.TransparentP2SH => 3,
		UnifiedTypeCodes.TransparentP2PKH => 4,
		_ => 5,
	};

	/// <summary>
	/// The human readable parts for Unified Addresses.
	/// </summary>
	private protected static class HumanReadablePart
	{
		/// <summary>
		/// For UA revision 0.
		/// </summary>
		internal static class R0
		{
			/// <summary>
			/// The human-readable part of a Unified Address on mainnet, revision 0.
			/// </summary>
			internal const string MainNet = "u";

			/// <summary>
			/// The human-readable part of a Unified Address on testnet, revision 0.
			/// </summary>
			internal const string TestNet = $"{MainNet}test";
		}

		/// <summary>
		/// For UA revision 1.
		/// </summary>
		internal static class R1
		{
			/// <summary>
			/// The human-readable part of a Unified Address on mainnet, revision 1.
			/// </summary>
			internal const string MainNet = "ur";

			/// <summary>
			/// The human-readable part of a Unified Address on testnet, revision 1.
			/// </summary>
			internal const string TestNet = $"{MainNet}test";
		}

		/// <summary>
		/// For UA revision 2.
		/// </summary>
		internal static class R2
		{
			/// <summary>
			/// Shielded-only Revision 2 Unified Addresses.
			/// </summary>
			internal static class Shielded
			{
				/// <summary>
				/// The human-readable part of a shielded-only Unified Address on mainnet, revision 2.
				/// </summary>
				internal const string MainNet = "zu";

				/// <summary>
				/// The human-readable part of a shielded-only Unified Address on testnet, revision 2.
				/// </summary>
				internal const string TestNet = $"{MainNet}test";
			}

			/// <summary>
			/// Transparent-including Revision 2 Unified Addresses.
			/// </summary>
			internal static class Transparent
			{
				/// <summary>
				/// The human-readable part of a transparent-including Unified Address on mainnet, revision 2.
				/// </summary>
				internal const string MainNet = "tu";

				/// <summary>
				/// The human-readable part of a transparent-including Unified Address on testnet, revision 2.
				/// </summary>
				internal const string TestNet = $"{MainNet}test";
			}
		}
	}
}
