use std::{convert::Infallible, num::NonZeroU32, path::Path};

use crate::interop::{DbInit, TransparentNote};
use crate::sql_statements::GET_UNSPENT_TRANSPARENT_NOTES;
use crate::util::zip317_helper;
use crate::{
    backing_store::{Db, WalletRng, wallet_scan_lock},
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
    let mut candidates = Vec::new();
    for (receiver, (origin, _)) in &account_receivers {
        if requested_receiver.is_some_and(|requested| requested != *receiver) {
            continue;
        }

        let value =
            shielding_spendable_value(&db.data, receiver, target_height, confirmations_policy)?;
        candidates.push((*receiver, origin.clone(), value));
    }

    let from_addrs =
        select_shielding_receivers(requested_receiver, candidates, shielding_threshold)?;

    let mut result = Vec::new();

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

    let write_lock = wallet_scan_lock(&db.path)?;
    let txids = {
        let _writes = write_lock.lock_owned().await;
        create_proposed_transactions::<_, _, Infallible, _, Infallible, _>(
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
        )?
    };

    for txid in txids {
        result.push(transmit_transaction(txid, server_uri.clone(), &mut db.data).await?);
    }

    Ok(NonEmpty::from_vec(result).unwrap())
}

/// Selects the transparent receivers whose outputs a shielding proposal should spend.
///
/// A requested receiver is considered alone. Automatic selection spends every qualifying
/// non-ephemeral legacy receiver, or exactly one ephemeral legacy receiver when no
/// non-ephemeral funds qualify. Zero-value receivers never qualify, including when the
/// threshold itself is zero. Qualifying post-quantum funds return an unsupported error
/// when they would otherwise be selected or silently omitted.
fn select_shielding_receivers(
    requested_receiver: Option<TransparentReceiver>,
    candidates: Vec<(TransparentReceiver, TransparentKeyOrigin, Zatoshis)>,
    shielding_threshold: Zatoshis,
) -> Result<Vec<TransparentReceiver>, Error> {
    let mut shielding_balances = Vec::new();
    let mut pq_shielding_balances = Vec::new();
    let mut available = Zatoshis::ZERO;
    for (receiver, origin, value) in candidates {
        if requested_receiver.is_some_and(|requested| requested != receiver) {
            continue;
        }
        if (requested_receiver.is_some() || receiver.is_legacy()) && value > available {
            available = value;
        }
        if value.is_zero() || value < shielding_threshold {
            continue;
        }
        if receiver.is_legacy() {
            shielding_balances.push((receiver, origin));
        } else {
            pq_shielding_balances.push((receiver, origin));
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

    if from_addrs.is_empty() {
        return Err(Error::InsufficientFunds {
            required: shielding_threshold,
            available,
        });
    }

    Ok(from_addrs)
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
    use zcash_address::unified::{PqP2shReceiver, PqScheme};

    use crate::test_constants::setup_test;

    use super::*;

    fn legacy(tag: u8) -> TransparentReceiver {
        TransparentReceiver::Legacy(TransparentAddress::PublicKeyHash([tag; 20]))
    }

    fn pq(tag: u8) -> TransparentReceiver {
        TransparentReceiver::PqP2sh(PqP2shReceiver::from_parts(PqScheme::BONSAI, [tag; 32]))
    }

    fn external() -> TransparentKeyOrigin {
        TransparentKeyOrigin::Derived {
            scope: TransparentKeyScope::EXTERNAL,
        }
    }

    fn ephemeral() -> TransparentKeyOrigin {
        TransparentKeyOrigin::Derived {
            scope: TransparentKeyScope::EPHEMERAL,
        }
    }

    fn zat(value: u64) -> Zatoshis {
        Zatoshis::from_u64(value).unwrap()
    }

    #[tokio_shared_rt::test(flavor = "multi_thread")]
    async fn test_get_unshielded_utxos() {
        let mut setup = setup_test().await;
        let (_, _, account_id, _) = setup.create_account().await.unwrap();
        setup.sync().await;

        let utxos = get_unshielded_utxos(setup.db_init, account_id).unwrap();
        assert_eq!(0, utxos.len());
    }

    #[test]
    fn requested_address_ignores_other_receivers() {
        let requested = legacy(1);
        let selected = select_shielding_receivers(
            Some(requested),
            vec![
                (requested, external(), zat(50_000)),
                (legacy(2), external(), zat(80_000)),
            ],
            zat(10_000),
        )
        .unwrap();
        assert_eq!(selected, vec![requested]);
    }

    #[test]
    fn below_threshold_reports_available_balance() {
        let requested = legacy(1);
        let err = select_shielding_receivers(
            Some(requested),
            vec![
                (requested, external(), zat(50_000)),
                (legacy(2), external(), zat(80_000)),
            ],
            zat(100_000),
        )
        .unwrap_err();
        match err {
            Error::InsufficientFunds {
                required,
                available,
            } => {
                assert_eq!(required, zat(100_000));
                assert_eq!(available, zat(50_000));
            }
            other => panic!("unexpected error: {other:?}"),
        }
    }

    #[test]
    fn automatic_selection_reports_largest_legacy_balance() {
        let err = select_shielding_receivers(
            None,
            vec![
                (legacy(1), external(), zat(20_000)),
                (legacy(2), ephemeral(), zat(40_000)),
                (pq(3), external(), zat(90_000)),
            ],
            zat(100_000),
        )
        .unwrap_err();
        match err {
            Error::InsufficientFunds { available, .. } => assert_eq!(available, zat(40_000)),
            other => panic!("unexpected error: {other:?}"),
        }
    }

    #[test]
    fn zero_threshold_skips_empty_post_quantum_receivers() {
        let funded = legacy(1);
        let selected = select_shielding_receivers(
            None,
            vec![
                (funded, external(), zat(25_000)),
                (pq(2), external(), Zatoshis::ZERO),
            ],
            Zatoshis::ZERO,
        )
        .unwrap();
        assert_eq!(selected, vec![funded]);
    }

    #[test]
    fn automatic_selection_rejects_qualifying_non_ephemeral_pq() {
        let err = select_shielding_receivers(
            None,
            vec![
                (legacy(1), external(), zat(50_000)),
                (pq(2), external(), zat(50_000)),
            ],
            zat(10_000),
        )
        .unwrap_err();
        match err {
            Error::InvalidArgument(message) => {
                assert!(message.contains("Post-quantum") || message.contains("post-quantum"));
            }
            other => panic!("unexpected error: {other:?}"),
        }
    }

    #[test]
    fn automatic_selection_keeps_legacy_when_only_ephemeral_pq_qualifies() {
        let funded = legacy(1);
        let selected = select_shielding_receivers(
            None,
            vec![
                (funded, external(), zat(50_000)),
                (pq(2), ephemeral(), zat(50_000)),
            ],
            zat(10_000),
        )
        .unwrap();
        assert_eq!(selected, vec![funded]);
    }

    #[test]
    fn automatic_selection_uses_one_ephemeral_legacy_receiver() {
        let first = legacy(1);
        let selected = select_shielding_receivers(
            None,
            vec![
                (first, ephemeral(), zat(50_000)),
                (legacy(2), ephemeral(), zat(60_000)),
            ],
            zat(10_000),
        )
        .unwrap();
        assert_eq!(selected, vec![first]);
    }
}
