// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

/// <summary>
/// Contains the recognized and unrecognized receivers for a <see cref="UnifiedAddress"/>.
/// </summary>
[DebuggerDisplay($"{{{nameof(Address)},nq}}")]
internal class CompoundUnifiedAddress : UnifiedAddress
{
	[DebuggerBrowsable(DebuggerBrowsableState.Never)]
	private ReadOnlyCollection<ZcashAddress> receivers;

	/// <summary>
	/// Initializes a new instance of the <see cref="CompoundUnifiedAddress"/> class.
	/// </summary>
	/// <param name="address">The Unified Address from which this instance was constructed.</param>
	/// <param name="receivers">The embedded receivers in this unified address, in order of preference.</param>
	/// <param name="revision"><inheritdoc cref="UnifiedAddress(string, int)" path="/param[@name='revision']"/></param>
	/// <param name="network">The network encoded by the address prefix.</param>
	/// <param name="unrecognizedReceivers">Unrecognized receivers retained from the original encoding.</param>
	/// <param name="hasIgnoredMetadata">Whether the original encoding contained optional metadata that decoding ignored.</param>
	internal CompoundUnifiedAddress(string address, ReadOnlyCollection<ZcashAddress> receivers, int revision, ZcashNetwork network, IReadOnlyList<UnrecognizedReceiver>? unrecognizedReceivers = null, bool hasIgnoredMetadata = false)
		: base(address, revision)
	{
		this.receivers = receivers;
		this.Network = network;
		this.UnrecognizedReceivers = unrecognizedReceivers ?? Array.Empty<UnrecognizedReceiver>();
		this.HasIgnoredMetadata = hasIgnoredMetadata;
	}

	/// <inheritdoc/>
	public override ZcashNetwork Network { get; }

	/// <inheritdoc/>
	public override bool HasShieldedReceiver => this.receivers.Any(r => r.HasShieldedReceiver);

	/// <inheritdoc/>
	public override IReadOnlyList<ZcashAddress> Receivers => this.receivers;

	/// <inheritdoc/>
	internal override bool HasUnrecognizedReceiver => this.UnrecognizedReceivers.Count > 0;

	/// <inheritdoc/>
	internal override IReadOnlyList<UnrecognizedReceiver> UnrecognizedReceivers { get; }

	/// <inheritdoc/>
	internal override bool HasIgnoredMetadata { get; }

	/// <inheritdoc/>
	internal override int ReceiverEncodingLength
	{
		get
		{
			return this.receivers.Count == 1 && !this.HasUnrecognizedReceiver
				? this.receivers[0].ReceiverEncodingLength
				: throw new NotSupportedException("This unified address is not a raw receiver address.");
		}
	}

	/// <inheritdoc/>
	internal override byte UnifiedTypeCode
	{
		get
		{
			return this.receivers.Count == 1 && !this.HasUnrecognizedReceiver
				? this.receivers[0].UnifiedTypeCode
				: throw new NotSupportedException("This unified address is not a raw receiver address and cannot be embedded into another unified address.");
		}
	}

	/// <inheritdoc/>
	public unsafe override TPoolReceiver? GetPoolReceiver<TPoolReceiver>()
	{
		foreach (ZcashAddress receiver in this.receivers)
		{
			if (receiver.GetPoolReceiver<TPoolReceiver>() is TPoolReceiver poolReceiver)
			{
				return poolReceiver;
			}
		}

		return null;
	}

	/// <inheritdoc/>
	internal override int GetReceiverEncoding(Span<byte> output)
	{
		return this.receivers.Count == 1 && !this.HasUnrecognizedReceiver
			? this.receivers[0].GetReceiverEncoding(output)
			: throw new NotSupportedException("This unified address is not a raw receiver address.");
	}
}
