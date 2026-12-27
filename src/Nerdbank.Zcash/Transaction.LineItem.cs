// Copyright (c) IronPigeon, LLC. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Nerdbank.Zcash;

public partial record Transaction
{
	/// <summary>
	/// Describes an individual line item (a spend or a receive) in a transaction.
	/// </summary>
	/// <param name="ToAddress">The receiver of this ZEC.</param>
	/// <param name="Amount">The amount spent.</param>
	/// <param name="Memo">The memo included for this recipient.</param>
	public record struct LineItem(ZcashAddress ToAddress, decimal Amount, in Memo Memo)
	{
		private Pool? pool;

		/// <summary>
		/// Gets or initializes the pool that received this note.
		/// </summary>
		/// <remarks>When not explicitly initialized, the pool is inferred from the receiving address.</remarks>
		public Pool Pool
		{
			get => this.pool ?? this.ToAddress switch
			{
				TransparentAddress => Pool.Transparent,
				TransparentPqAddress => Pool.Transparent,
				SaplingAddress => Pool.Sapling,
				OrchardAddress => Pool.Orchard,
				UnifiedAddress { HasShieldedReceiver: false, HasUnrecognizedReceiver: false } => Pool.Transparent,
				UnifiedAddress { HasUnrecognizedReceiver: false, Receivers: [_] } ua => InferSingleReceiverPool(ua),
				null => throw new InvalidOperationException("This struct hasn't been initialized."),
				_ => throw new NotSupportedException(),
			};
			init => this.pool = value;
		}

		private static Pool InferSingleReceiverPool(UnifiedAddress ua)
		{
			if (ua.GetPoolReceiver<OrchardReceiver>() is not null)
			{
				return Pool.Orchard;
			}

			if (ua.GetPoolReceiver<SaplingReceiver>() is not null)
			{
				return Pool.Sapling;
			}

			if (ua.GetPoolReceiver<TransparentPqReceiver>() is not null
				|| ua.GetPoolReceiver<TransparentP2PKHReceiver>() is not null
				|| ua.GetPoolReceiver<TransparentP2SHReceiver>() is not null)
			{
				return Pool.Transparent;
			}

			throw new NotSupportedException();
		}
	}
}
