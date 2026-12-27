// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

/// <summary>
/// A Unified Address that carries a single post-quantum transparent receiver.
/// </summary>
/// <remarks>
/// <para>
/// <see href="https://zips.z.cash/zip-0273">ZIP-273</see> does not define a standalone Base58 address for a
/// post-quantum destination. The address is a ZIP-316 Revision 2 Unified Address with the transparent-including
/// <c>tu</c> prefix.
/// </para>
/// </remarks>
[DebuggerDisplay($"{{{nameof(Address)},nq}}")]
public class TransparentPqAddress : UnifiedAddress
{
	[DebuggerBrowsable(DebuggerBrowsableState.Never)]
	private readonly TransparentPqReceiver receiver;
	[DebuggerBrowsable(DebuggerBrowsableState.Never)]
	private readonly ZcashNetwork network;
	private ReadOnlyCollection<ZcashAddress>? receivers;

	/// <inheritdoc cref="TransparentPqAddress(string, in TransparentPqReceiver, ZcashNetwork, bool)"/>
	public TransparentPqAddress(in TransparentPqReceiver receiver, ZcashNetwork network = ZcashNetwork.MainNet)
		: base(CreateAddress(receiver, network, UnifiedEncodingMetadata.Default), revision: 2)
	{
		this.receiver = receiver;
		this.network = network;
	}

	/// <summary>
	/// Initializes a new instance of the <see cref="TransparentPqAddress"/> class.
	/// </summary>
	/// <param name="address"><inheritdoc cref="ZcashAddress(string)" path="/param"/></param>
	/// <param name="receiver">The encoded receiver.</param>
	/// <param name="network">The network to which this address belongs.</param>
	/// <param name="hasIgnoredMetadata">Whether the original encoding contained optional metadata that decoding ignored.</param>
	internal TransparentPqAddress(string address, in TransparentPqReceiver receiver, ZcashNetwork network, bool hasIgnoredMetadata = false)
		: base(address, revision: 2)
	{
		this.receiver = receiver;
		this.network = network;
		this.HasIgnoredMetadata = hasIgnoredMetadata;
	}

	/// <inheritdoc/>
	public override ZcashNetwork Network => this.network;

	/// <inheritdoc/>
	public override bool HasShieldedReceiver => false;

	/// <inheritdoc/>
	public override IReadOnlyList<ZcashAddress> Receivers => this.receivers ??= new ReadOnlyCollection<ZcashAddress>(new[] { this });

	/// <inheritdoc/>
	internal override bool HasIgnoredMetadata { get; }

	/// <inheritdoc/>
	internal override byte UnifiedTypeCode => TransparentPqReceiver.UnifiedReceiverTypeCode;

	/// <inheritdoc/>
	internal override int ReceiverEncodingLength => TransparentPqReceiver.Length;

	/// <inheritdoc/>
	public override TPoolReceiver? GetPoolReceiver<TPoolReceiver>() => AsReceiver<TransparentPqReceiver, TPoolReceiver>(this.receiver);

	/// <inheritdoc/>
	internal override int GetReceiverEncoding(Span<byte> output) => this.receiver.Encode(output);

	/// <summary>
	/// Creates the Revision 2 <c>tu</c> encoding of a post-quantum receiver.
	/// </summary>
	/// <param name="receiver">The receiver to encode.</param>
	/// <param name="network">The network to encode for.</param>
	/// <param name="metadata">The metadata to include.</param>
	/// <returns>The encoded address.</returns>
	private static string CreateAddress(in TransparentPqReceiver receiver, ZcashNetwork network, UnifiedEncodingMetadata metadata)
	{
		string humanReadablePart = network switch
		{
			ZcashNetwork.MainNet => HumanReadablePart.R2.Transparent.MainNet,
			ZcashNetwork.TestNet => HumanReadablePart.R2.Transparent.TestNet,
			_ => throw new NotSupportedException(Strings.FormatUnrecognizedNetwork(network)),
		};

		return UnifiedEncoding.Encode(humanReadablePart, new IUnifiedEncodingElement[] { new ReceiverElement(receiver) }, metadata);
	}

	private readonly struct ReceiverElement : IUnifiedEncodingElement
	{
		private readonly TransparentPqReceiver receiver;

		/// <summary>
		/// Initializes a new instance of the <see cref="ReceiverElement"/> struct.
		/// </summary>
		/// <param name="receiver">The receiver to encode.</param>
		internal ReceiverElement(in TransparentPqReceiver receiver) => this.receiver = receiver;

		/// <inheritdoc/>
		public byte UnifiedTypeCode => TransparentPqReceiver.UnifiedReceiverTypeCode;

		/// <inheritdoc/>
		public int UnifiedDataLength => TransparentPqReceiver.Length;

		/// <inheritdoc/>
		public int WriteUnifiedData(Span<byte> destination) => this.receiver.Encode(destination);
	}
}
