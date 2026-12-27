use std::{convert::Infallible, num::NonZeroU32, path::Path};

use crate::interop::{DbInit, TransparentNote};
use crate::sql_statements::GET_UNSPENT_TRANSPARENT_NOTES;
use crate::util::zip317_helper;
use crate::{
    backing_store::{Db, WalletRng},
    error::Error,
    prover::get_prover,
    send::{SendTransactionResult, transmit_transaction},
};
use http::Uri;
use nonempty::NonEmpty;
use rusqlite::{Connection, named_params};
use zcash_client_backend::data_api::{
    CoinbaseFilter, InputSource, TransparentKeyOrigin, WalletRead,
    locking::{LockFilter, LockedInputPolicy},
    wallet::SpendPurpose,
};
use zcash_client_backend::{
    data_api::wallet::{self, create_proposed_transactions, propose_shielding},
    keys::{UnifiedSpendingKey, transparent::TransparentKeyScope},
    proposal::MaxTransactionSize,
    wallet::OvkPolicy,
};
use zcash_client_sqlite::{AccountUuid, util::SystemClock};
use zcash_keys::address::TransparentReceiver;
use zcash_protocol::memo::MemoBytes;
use zcash_protocol::{consensus::Network, value::Zatoshis};
use zcash_transparent::address::TransparentAddress;

#[allow(clippy::too_many_arguments)]
pub async fn shield_funds<P: AsRef<Path>>(
    data_file: P,
    server_uri: Uri,
    network: Network,
    account_uuid: AccountUuid,
    usk: &UnifiedSpendingKey,
    shielding_threshold: Zatoshis,
    address: Option<TransparentAddress>,
    memo: Option<MemoBytes>,
) -> Result<NonEmpty<SendTransactionResult>, Error> {
    let mut db = Db::init(data_file, network)?;

    // We want to be able to shield as soon as UTXOs appear in the mempool.
    let confirmations_policy = wallet::ConfirmationsPolicy::MIN;

    let target_height = db
        .data
        .get_target_and_anchor_heights(NonZeroU32::MIN)
        .map_err(Error::from)?
        .map(|(target, _)| target) // Include unconfirmed funds.
        .ok_or(Error::SyncFirst)?;

    let account_receivers = db
        .data
        .get_transparent_balances(account_uuid, target_height, confirmations_policy)
        .map_err(Error::from)?;

    // `get_transparent_balances` classifies spendable value for payments, which
    // still require confirmations under `ConfirmationsPolicy::MIN`. Shielding
    // with that policy may spend unconfirmed outputs, so thresholds use the
    // outputs that `propose_shielding` itself will consider.
    let requested_receiver = address.map(TransparentReceiver::from);
    let mut shielding_balances = Vec::new();
    let mut pq_shielding_balances = Vec::new();
    let mut available = Zatoshis::ZERO;
    for (receiver, (origin, _)) in &account_receivers {
        if requested_receiver.is_some_and(|requested| requested != *receiver) {
            continue;
        }

        let value =
            shielding_spendable_value(&db.data, receiver, target_height, confirmations_policy)?;
        if (requested_receiver.is_some() || receiver.is_legacy()) && value > available {
            available = value;
        }
        if value < shielding_threshold {
            continue;
        }
        if receiver.is_legacy() {
            shielding_balances.push((*receiver, origin.clone()));
        } else {
            pq_shielding_balances.push((*receiver, origin.clone()));
        }
    }

    // If a specific address is specified, or balance only exists for one address, select the
    // value for that address.
    //
    // Otherwise, if there are any non-ephemeral addresses, select value for all those
    // addresses. See the warnings associated with the documentation of the
    // `transparent_receiver` argument in the method documentation for privacy considerations.
    //
    // Finally, if there are only ephemeral addresses, select value for exactly one of those
    // addresses.
    let from_addrs: Vec<TransparentReceiver> = match requested_receiver {
        Some(receiver) => {
            if pq_shielding_balances
                .iter()
                .any(|(candidate, _)| *candidate == receiver)
            {
                return Err(Error::InvalidArgument(
                    "Shielding post-quantum transparent funds is not supported.".to_string(),
                ));
            }
            shielding_balances
                .iter()
                .find(|(candidate, _)| *candidate == receiver)
                .map(|(candidate, _)| *candidate)
                .into_iter()
                .collect()
        }
        None => {
            let is_ephemeral = |origin: &TransparentKeyOrigin| {
                matches!(
                    origin,
                    TransparentKeyOrigin::Derived {
                        scope: TransparentKeyScope::EPHEMERAL
                    }
                )
            };
            let (ephemeral, non_ephemeral): (Vec<_>, Vec<_>) = shielding_balances
                .into_iter()
                .partition(|(_, origin)| is_ephemeral(origin));
            let (pq_ephemeral, pq_non_ephemeral): (Vec<_>, Vec<_>) = pq_shielding_balances
                .into_iter()
                .partition(|(_, origin)| is_ephemeral(origin));

            // Automatic selection spends every qualifying non-ephemeral receiver,
            // so a post-quantum receiver in that set cannot be omitted silently.
            if !pq_non_ephemeral.is_empty()
                || (non_ephemeral.is_empty() && ephemeral.is_empty() && !pq_ephemeral.is_empty())
            {
                return Err(Error::InvalidArgument(
                    "Shielding post-quantum transparent funds is not supported.".to_string(),
                ));
            }

            if non_ephemeral.is_empty() {
                ephemeral
                    .into_iter()
                    .take(1)
                    .map(|(addr, _)| addr)
                    .collect()
            } else {
                non_ephemeral.into_iter().map(|(addr, _)| addr).collect()
            }
        }
    };

    let mut result = Vec::new();

    if from_addrs.is_empty() {
        return Err(Error::InsufficientFunds {
            required: shielding_threshold,
            available,
        });
    };

    let (change_strategy, input_selector) = zip317_helper(memo);

    let proposal = propose_shielding::<_, _, _, _, Infallible>(
        &mut db.data,
        &network,
        &input_selector,
        &change_strategy,
        shielding_threshold,
        &from_addrs,
        account_uuid,
        confirmations_policy,
        CoinbaseFilter::default(),
        MaxTransactionSize::default(),
        None,
    )?;

    let prover = get_prover()?;

    let txids = create_proposed_transactions::<_, _, Infallible, _, Infallible, _>(
        &mut db.data,
        &network,
        &SystemClock,
        &mut WalletRng::default(),
        &prover,
        &prover,
        &wallet::SpendingKeys::from_unified_spending_key(usk.to_owned()),
        OvkPolicy::Sender,
        &proposal,
        None,
    )?;

    for txid in txids {
        result.push(transmit_transaction(txid, server_uri.clone(), &mut db.data).await?);
    }

    Ok(NonEmpty::from_vec(result).unwrap())
}

fn shielding_spendable_value(
    wallet: &zcash_client_sqlite::WalletDb<Connection, Network, SystemClock, WalletRng>,
    receiver: &TransparentReceiver,
    target_height: zcash_client_backend::data_api::wallet::TargetHeight,
    confirmations_policy: wallet::ConfirmationsPolicy,
) -> Result<Zatoshis, Error> {
    let outputs = wallet
        .get_spendable_transparent_outputs(
            receiver,
            target_height,
            confirmations_policy,
            SpendPurpose::Shielding,
            CoinbaseFilter::AllTransparentOutputs,
            LockFilter::Policy(&LockedInputPolicy::Exclude),
        )
        .map_err(Error::from)?;

    outputs
        .iter()
        .map(|output| output.value())
        .sum::<Option<Zatoshis>>()
        .ok_or(Error::InvalidAmount)
}

/// Returns a list of unshielded UTXOs for the given account,
/// sorted by height (ascending).
pub fn get_unshielded_utxos(
    config: DbInit,
    account_id: AccountUuid,
) -> Result<Vec<TransparentNote>, Error> {
    let conn = Connection::open(config.data_file)?;
    let mut balances_query = conn.prepare(GET_UNSPENT_TRANSPARENT_NOTES)?;
    let mut rows = balances_query.query(named_params! {
        ":account_uuid": account_id.expose_uuid(),
    })?;

    let mut utxos = vec![];
    while let Some(row) = rows.next()? {
        let zats: u64 = row.get("value_zat")?;
        let address: String = row.get("address")?;
        utxos.push(TransparentNote {
            value: zats,
            recipient: address,
        })
    }

    Ok(utxos)
}

#[cfg(test)]
mod tests {
    use crate::test_constants::setup_test;

    use super::*;

    #[tokio_shared_rt::test(flavor = "multi_thread")]
    async fn test_get_unshielded_utxos() {
        let mut setup = setup_test().await;
        let (_, _, account_id, _) = setup.create_account().await.unwrap();
        setup.sync().await;

        let utxos = get_unshielded_utxos(setup.db_init, account_id).unwrap();
        assert_eq!(0, utxos.len());
    }
}
