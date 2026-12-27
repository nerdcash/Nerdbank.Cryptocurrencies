// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

/// <summary>
/// An unrecognized Unified Address receiver retained for forward-compatible decoding.
/// </summary>
internal readonly struct UnrecognizedReceiver
{
	/// <summary>
	/// Initializes a new instance of the <see cref="UnrecognizedReceiver"/> struct.
	/// </summary>
	/// <param name="typeCode">The unrecognized receiver typecode.</param>
	/// <param name="data">The receiver payload.</param>
	internal UnrecognizedReceiver(uint typeCode, ReadOnlyMemory<byte> data)
	{
		this.TypeCode = typeCode;
		this.Data = data.ToArray();
	}

	/// <summary>
	/// Gets the unrecognized receiver typecode.
	/// </summary>
	internal uint TypeCode { get; }

	/// <summary>
	/// Gets the receiver payload.
	/// </summary>
	internal ReadOnlyMemory<byte> Data { get; }
}
