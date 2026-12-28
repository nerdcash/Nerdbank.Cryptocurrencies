// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

/// <summary>
/// A receiver that contains the parameters required to send Zcash to a post-quantum transparent destination.
/// </summary>
/// <remarks>
/// <para>
/// The receiver is 33 bytes: a scheme identifier followed by a 32-byte commitment to the spending script,
/// as specified in <see href="https://zips.z.cash/zip-0273">ZIP-273</see>.
/// </para>
/// <para>
/// Consumers MUST accept every scheme byte, including schemes they do not recognize.
/// </para>
/// </remarks>
[InlineArray(Length)]
public struct TransparentPqReceiver : IUnifiedPoolReceiver, IEquatable<TransparentPqReceiver>
{
	/// <summary>
	/// Gets the length of the receiver, in bytes.
	/// </summary>
	public const int Length = SchemeLength + CommitmentLength;

	/// <summary>
	/// The scheme identifier for Bonsai, as specified in <see href="https://zips.z.cash/zip-0274">ZIP-274</see>.
	/// </summary>
	public const byte BonsaiScheme = 1;

	private const int SchemeLength = 1;
	private const int CommitmentLength = 32;
	private byte schemeAndCommitment;

	/// <summary>
	/// Initializes a new instance of the <see cref="TransparentPqReceiver"/> struct.
	/// </summary>
	/// <param name="receiver">The 33-byte receiver encoding: scheme followed by the 32-byte commitment.</param>
	/// <exception cref="ArgumentException">Thrown when the arguments have an unexpected length.</exception>
	public TransparentPqReceiver(ReadOnlySpan<byte> receiver)
	{
		if (receiver.Length != Length)
		{
			throw new ArgumentException($"Length must be exactly {Length}, but was {receiver.Length}.", nameof(receiver));
		}

		receiver.CopyTo(this);
	}

	/// <summary>
	/// Initializes a new instance of the <see cref="TransparentPqReceiver"/> struct.
	/// </summary>
	/// <param name="scheme">The signature scheme within format 0.</param>
	/// <param name="commitment">The 32-byte commitment to the spending script.</param>
	/// <exception cref="ArgumentException">Thrown when <paramref name="commitment"/> has an unexpected length.</exception>
	public TransparentPqReceiver(byte scheme, ReadOnlySpan<byte> commitment)
	{
		if (commitment.Length != CommitmentLength)
		{
			throw new ArgumentException($"Length must be exactly {CommitmentLength}, but was {commitment.Length}.", nameof(commitment));
		}

		this[0] = scheme;
		commitment.CopyTo(this[SchemeLength..]);
	}

	/// <inheritdoc cref="IUnifiedPoolReceiver.UnifiedReceiverTypeCode"/>
	public static byte UnifiedReceiverTypeCode => UnifiedTypeCodes.TransparentPqP2SH;

	/// <inheritdoc/>
	public readonly Pool Pool => Pool.Transparent;

	/// <summary>
	/// Gets the signature scheme within format 0.
	/// </summary>
	public readonly byte Scheme => this[0];

	/// <summary>
	/// Gets the 32-byte commitment to the spending script.
	/// </summary>
	[UnscopedRef]
	public readonly ReadOnlySpan<byte> Commitment => this[SchemeLength..];

	/// <inheritdoc />
	readonly int IPoolReceiver.EncodingLength => Length;

	/// <inheritdoc/>
	public readonly int Encode(Span<byte> buffer) => this[..].CopyToRetLength(buffer);

	/// <inheritdoc/>
	readonly bool IEquatable<TransparentPqReceiver>.Equals(TransparentPqReceiver other) => this.Equals(other);

	/// <inheritdoc cref="IEquatable{T}.Equals(T)"/>
	public readonly bool Equals(in TransparentPqReceiver other) => this[..].SequenceEqual(other[..]);

	/// <inheritdoc/>
	public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is TransparentPqReceiver other && this.Equals(other);

	/// <inheritdoc/>
	public override readonly int GetHashCode()
	{
		HashCode hashCode = default;
		hashCode.AddBytes(this[..]);
		return hashCode.ToHashCode();
	}
}
