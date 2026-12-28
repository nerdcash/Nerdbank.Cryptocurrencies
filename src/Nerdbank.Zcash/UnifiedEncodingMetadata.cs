// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

/// <summary>
/// Metadata that can be associated with a unified address or viewing key.
/// </summary>
public record UnifiedEncodingMetadata
{
	/// <summary>
	/// Gets an instance of <see cref="UnifiedEncodingMetadata"/> with default values.
	/// </summary>
	public static readonly UnifiedEncodingMetadata Default = new();

	/// <summary>
	/// The maximum Unix time, in seconds, that <see cref="DateTimeOffset"/> can represent.
	/// </summary>
	private const ulong MaxExpirationUnixTimeSeconds = 253402300799;

	private ulong? expirationTimeSeconds;

	/// <summary>
	/// Gets the Address Expiry Time as Unix seconds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// ZIP-316 stores this value as an unsigned 64-bit integer, including timestamps that
	/// <see cref="DateTimeOffset"/> cannot represent.
	/// </para>
	/// <para>
	/// When applied to a viewing key, using this key after its expiration is allowed,
	/// but this value must flow to any other keys or addresses derived from this key.
	/// </para>
	/// <para>
	/// When applied to an address, transactions that send to this address
	/// must be set to expire on a block height expected to be mined no later than
	/// 24 hours within the time specified by this property.
	/// </para>
	/// <para>
	/// When this and <see cref="ExpirationHeight"/> are both set, both must be honored.
	/// </para>
	/// </remarks>
	/// <devremarks>
	/// This value is associated with <see cref="UnifiedTypeCodes.ExpirationByUnixTimeTypeCode"/>.
	/// </devremarks>
	public ulong? ExpirationTimeSeconds
	{
		get => this.expirationTimeSeconds;
		init => this.expirationTimeSeconds = value;
	}

	/// <summary>
	/// Gets the date after which an address this value is applied to expires.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This property returns <see langword="null"/> when <see cref="ExpirationTimeSeconds"/> is absent
	/// or is outside the range that <see cref="DateTimeOffset"/> can represent.
	/// </para>
	/// <para>
	/// When applied to a viewing key, using this key after its expiration is allowed,
	/// but this value must flow to any other keys or addresses derived from this key.
	/// </para>
	/// <para>
	/// When applied to an address, transactions that send to this address
	/// must be set to expire on a block height expected to be mined no later than
	/// 24 hours within the time specified by this property.
	/// </para>
	/// <para>
	/// When this and <see cref="ExpirationHeight"/> are both set, both must be honored.
	/// </para>
	/// </remarks>
	/// <devremarks>
	/// This value is associated with <see cref="UnifiedTypeCodes.ExpirationByUnixTimeTypeCode"/>.
	/// </devremarks>
	public DateTimeOffset? ExpirationDate
	{
		get => this.expirationTimeSeconds is ulong seconds && seconds <= MaxExpirationUnixTimeSeconds
			? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
			: null;
		init => this.expirationTimeSeconds = value is null ? null : checked((ulong)value.Value.ToUnixTimeSeconds());
	}

	/// <summary>
	/// Gets the block height at which this key expires.
	/// </summary>
	/// <remarks>
	/// <para>
	/// When applied to a viewing key, using this key after its expiration is allowed,
	/// but this value must flow to any other keys or addresses derived from this key.
	/// </para>
	/// <para>
	/// When applied to an address, transactions that send to this address must be set
	/// to expire on a block height no greater than the height specified by this property.
	/// To avoid information leakage on the blockchain, the transaction should <em>not</em>
	/// reduce its customary expiration block to accommodate this value, lest it disclose
	/// the expiration block of the recipient, allowing linking.
	/// Instead, if the customary expiration block would be greater than this value,
	/// the transaction should simply not be transmitted to the blockchain.
	/// </para>
	/// <para>
	/// When this and <see cref="ExpirationDate"/> are both set, both must be honored.
	/// </para>
	/// </remarks>
	/// <devremarks>
	/// This value is associated with <see cref="UnifiedTypeCodes.ExpirationByBlockHeightTypeCode"/>.
	/// </devremarks>
	public uint? ExpirationHeight { get; init; }

	/// <summary>
	/// Gets a value indicating whether this metadata has any must-understand metadata.
	/// </summary>
	internal bool HasMustUnderstandMetadata => this.ExpirationTimeSeconds.HasValue || this.ExpirationHeight.HasValue;

	/// <summary>
	/// Tries to decode a value for <see cref="ExpirationTimeSeconds"/> from its unified encoding.
	/// </summary>
	/// <param name="span">The encoded metadata payload.</param>
	/// <param name="expirationTimeSeconds">Receives the decoded Unix time when the payload is valid.</param>
	/// <returns><see langword="true"/> if <paramref name="span"/> is a valid 8-byte expiry time; otherwise <see langword="false"/>.</returns>
	internal static bool TryDecodeExpirationTimeSeconds(ReadOnlySpan<byte> span, out ulong expirationTimeSeconds)
	{
		if (span.Length != 8)
		{
			expirationTimeSeconds = 0;
			return false;
		}

		expirationTimeSeconds = BitUtilities.ReadUInt64LE(span);
		return true;
	}

	/// <summary>
	/// Tries to decode a value for <see cref="ExpirationHeight"/> from its unified encoding.
	/// </summary>
	/// <param name="span">The encoded metadata payload.</param>
	/// <param name="expirationHeight">Receives the decoded expiration height when the payload is valid.</param>
	/// <returns><see langword="true"/> if <paramref name="span"/> is a valid 4-byte expiry height; otherwise <see langword="false"/>.</returns>
	internal static bool TryDecodeExpirationHeight(ReadOnlySpan<byte> span, out uint expirationHeight)
	{
		if (span.Length != 4)
		{
			expirationHeight = 0;
			return false;
		}

		expirationHeight = BitUtilities.ReadUInt32LE(span);
		return true;
	}

	/// <summary>
	/// Gets the unified elements that represent this metadata.
	/// </summary>
	/// <returns>A sequence of elements.</returns>
	internal IEnumerable<IUnifiedEncodingElement> GetElements()
	{
		if (this.ExpirationTimeSeconds.HasValue)
		{
			byte[] data = new byte[8];
			BitUtilities.WriteLE(this.ExpirationTimeSeconds.Value, data);
			yield return new Element
			{
				UnifiedTypeCode = UnifiedTypeCodes.ExpirationByUnixTimeTypeCode,
				UnifiedData = data,
				UnifiedDataLength = data.Length,
			};
		}

		if (this.ExpirationHeight.HasValue)
		{
			byte[] data = new byte[4];
			BitUtilities.WriteLE(this.ExpirationHeight.Value, data);
			yield return new Element
			{
				UnifiedTypeCode = UnifiedTypeCodes.ExpirationByBlockHeightTypeCode,
				UnifiedData = data,
				UnifiedDataLength = data.Length,
			};
		}
	}

	private class Element : IUnifiedEncodingElement
	{
		public required byte UnifiedTypeCode { get; init; }

		public required int UnifiedDataLength { get; init; }

		internal required ReadOnlyMemory<byte> UnifiedData { get; init; }

		public int WriteUnifiedData(Span<byte> destination)
		{
			this.UnifiedData.Span.CopyTo(destination);
			return this.UnifiedData.Length;
		}
	}
}
