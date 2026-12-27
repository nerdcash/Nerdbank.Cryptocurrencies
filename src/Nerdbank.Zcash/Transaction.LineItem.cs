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
				UnifiedAddress { HasUnrecognizedReceiver: false, Receivers: [{ } soleReceiver] } => soleReceiver switch
				{
					OrchardAddress => Pool.Orchard,
					SaplingAddress => Pool.Sapling,
					TransparentAddress => Pool.Transparent,
					TransparentPqAddress => Pool.Transparent,
					_ => throw new NotSupportedException(),
				},
				null => throw new InvalidOperationException("This struct hasn't been initialized."),
				_ => throw new NotSupportedException(),
			};
			init => this.pool = value;
		}
	}
}
