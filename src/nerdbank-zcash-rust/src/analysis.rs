use std::collections::HashMap;

use rusqlite::{Connection, OptionalExtension, named_params};
use zcash_client_sqlite::AccountUuid;
use zip32::Scope;

use zcash_client_backend::data_api::{
    AccountBalance, IRONWOOD_SHARD_HEIGHT, ORCHARD_SHARD_HEIGHT, SAPLING_SHARD_HEIGHT, WalletRead,
    wallet::{ConfirmationsPolicy, SpendPurpose, TargetHeight},
};
use zcash_primitives::transaction::builder::default_tx_expiry_delta;
use zcash_primitives::transaction::fees::zip317::{self, FeeRule};
use zcash_protocol::{
    PoolType, ShieldedPool,
    consensus::{BlockHeight, BranchId, Network, Parameters as _, UPGRADES_IN_ORDER},
};

use crate::{
    backing_store::{Db, hold_wallet_write_lock, wallet_scan_lock},
    error::Error,
    interop::DbInit,
    sql_statements::{
        clear_legacy_mempool_heights, get_birthday_heights_sql, get_unspent_notes_sql,
        get_unspent_transparent_by_mined_height_sql,
    },
};

pub struct BirthdayHeights {
    /// The original birthday height given at account creation if non-zero,
    /// otherwise the block number of the first transaction if any,
    /// otherwise the sapling activation height.
    pub original_birthday_height: u32,
    /// The block number of the first transaction if any.
    pub birthday_height: Option<u32>,
    /// The block number of the oldest unspent note or UTXO, if any.
    pub rebirth_height: Option<u32>,
}

pub fn get_birthday_heights(
    config: DbInit,
    account_uuid: &AccountUuid,
) -> Result<BirthdayHeights, Error> {
    let conn = Connection::open(config.data_file)?;
    let sql = get_birthday_heights_sql(&expiry_delta_sql(&config.network.into()));
    let heights = conn.query_row(
        &sql,
        named_params! {
            ":account_uuid": account_uuid.expose_uuid(),
            ":target_height": query_target_height(&conn)?,
        },
        |row| Ok((row.get(0)?, row.get::<_, Option<u32>>(1)?, row.get(2)?)),
    )?;

    Ok(BirthdayHeights {
        original_birthday_height: heights.0,
        birthday_height: heights.1,
        rebirth_height: heights.2,
    })
}

/// Balances that may be presented to a user in a wallet app.
/// The goal is to present a user-friendly and useful view of what the user has or can soon expect
/// *without* requiring the user to understand the details of the Zcash protocol.
///
/// Showing all these balances all the time may overwhelm the user with information.
/// A simpler view may present an overall balance as:
///
/// Name | Value
/// --- | ---
/// "Balance" | `spendable` - `minimum_fees` + `immature_change` + `immature_income` + `viewed`
/// "Incoming" | `incoming`
///
/// If dust is sent to the wallet, the simpler view's Incoming balance would include it,
/// only for it to evaporate when confirmed.
/// But incoming can always evaporate (e.g. a transaction expires before confirmation),
/// and the alternatives being to either hide that a transmission was made at all, or to include
/// the dust in other balances could be more misleading.
///
/// An app *could* choose to prominently warn the user if a significant proportion of the incoming balance is dust,
/// although this event seems very unlikely since it will cost the sender *more* than the amount the recipient is expecting
/// to 'fool' them into thinking they are receiving value.
/// The more likely scenario is that the sender is trying to send a small amount of value as a new user and doesn't realize
/// the value is too small to be useful.
/// A good Zcash wallet should prevent sending dust in the first place.
#[derive(Default)]
pub struct UserBalances {
    /// Available for immediate spending.
    /// Expected fees are *not* deducted from this value, but the app may do so by subtracting `minimum_fees`.
    /// `dust` is excluded from this value.
    ///
    /// For enhanced privacy, the minimum number of required confirmations to spend a note is usually greater than one.
    pub spendable: u64,

    /// The sum of the change notes that have insufficient confirmations to be spent.
    pub immature_change: u64,

    /// The minimum fees that can be expected to spend all `spendable + immature_change` funds in the wallet.
    /// This fee assumes all funds will be sent to a single note.
    ///
    /// Balances described by other fields in this struct are not included because they are not confirmed,
    /// they may amount to dust, or because as `immature_income` funds they may require shielding which has a cost
    /// and can change the amount of fees required to spend them (e.g. 3 UTXOs shielded together become only 1 note).
    pub minimum_fees: u64,

    /// The sum of non-change notes with a non-zero confirmation count that is less than the minimum required for spending,
    /// and all UTXOs (considering that UTXOs must be shielded before spending).
    /// `dust` is excluded from this value.
    ///
    /// As funds mature, this may not be the exact amount added to `spendable`, since the process of maturing
    /// may require shielding, which has a cost.
    pub immature_income: u64,

    /// The sum of all *confirmed* UTXOs and notes that are worth less than the fee to spend them,
    /// making them essentially inaccessible.
    pub dust: u64,

    /// The sum of all *unconfirmed* UTXOs and notes that are not change.
    /// This value includes any applicable `incoming_dust`.
    pub incoming: u64,

    /// The sum of all *unconfirmed* UTXOs and notes that are not change and are each counted as dust.
    pub incoming_dust: u64,

    /// Notes a view-only wallet decrypted and has not seen spent.
    ///
    /// A spending wallet reports zero. Those notes are in `spendable` or `immature_income`.
    /// A view-only wallet has no witness, so `spendable` stays zero and the observed total is
    /// here, including notes at or below the marginal fee.
    pub viewed: u64,
}

pub fn get_user_balances(
    config: &DbInit,
    account_uuid: &AccountUuid,
    confirmations_policy: ConfirmationsPolicy,
) -> Result<UserBalances, Error> {
    let network: Network = config.network.into();
    let db = Db::load(&config.data_file, network)?;
    // Scan commits take this lock. Holding it keeps a scan from publishing a new anchor
    // between the note query and the library balance overlay, without reserving the writer.
    let scan_lock = wallet_scan_lock(&db.path)?;
    let _scan = hold_wallet_write_lock(&scan_lock);
    let mut conn = Connection::open(&db.path)?;
    conn.busy_timeout(std::time::Duration::from_secs(30))?;
    // Older mempool rows stored height 0. The backend treats that height as mined, so clear
    // it before either the local query or the library overlay reads the wallet.
    // Height 0 is the legacy mempool marker. Clear it only while this read holds the
    // wallet lock, and only when such a row exists, so an ordinary load stays read-only.
    let has_legacy_mempool_height: bool = conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM transactions WHERE mined_height = 0)",
        [],
        |row| row.get(0),
    )?;
    if has_legacy_mempool_height {
        clear_legacy_mempool_heights(&conn)?;
    }
    let snapshot = conn.transaction()?;
    let fee_height = BlockHeight::from_u32(query_target_height(&snapshot)?);
    let marginal_fee: u64 = FeeRule::standard()
        .marginal_fee(&network, fee_height)
        .into();
    let minimum_fee: u64 = zip317::minimum_fee(&network, fee_height).into();
    let mut balances = UserBalances::default();
    let mut confirmed_shielded_notes = Vec::new();
    let mut transparent_confirmed_income = 0u64;
    let mut shielded_confirmed_dust = 0u64;
    let trusted_height =
        u32::from(fee_height).saturating_sub(u32::from(confirmations_policy.trusted()));
    // View-only shielded notes are reported from `viewed_value`. The legacy note query
    // classifies those same notes as spendable or immature and adds a spending fee, which
    // double-counts them once `viewed` is included. Transparent rows still use that query
    // only for a spending wallet. A view-only wallet classifies transparent outputs by
    // mined height after the shielded overlay, which does not need a shielded anchor.
    let view_only = !db.data.maintains_note_commitment_trees()?;
    let trusted_anchor = db
        .data
        .get_target_and_anchor_heights(confirmations_policy.trusted())?
        .map(|(_, anchor)| anchor);
    let pool_spendability = if view_only {
        HashMap::new()
    } else {
        shielded_pool_spendability(&snapshot, fee_height, confirmations_policy, trusted_anchor)?
    };
    // Confirmed rows stay visible while the wallet catches up. The upgraded backend
    // returns no anchor until the policy-depth window is fully scanned, and those
    // funds are not spendable yet, so they belong in the immature buckets.
    if !view_only {
        let sql = get_unspent_notes_sql(&expiry_delta_sql(&config.network.into()));
        let mut balances_query = snapshot.prepare(&sql)?;
        let mut rows = balances_query.query(named_params! {
            ":account_uuid": account_uuid.expose_uuid(),
            ":target_height": u32::from(fee_height),
        })?;

        while let Some(row) = rows.next()? {
            let mined_height: Option<u32> = row.get("block")?;
            let scanned_block: Option<u32> = row.get("scanned_block")?;
            let witness_settled_height: Option<u32> = row.get("witness_settled_height")?;
            let value: u64 = row.get("value")?;
            let output_pool: u8 = row.get("output_pool")?;
            let is_internal = row.get::<_, Option<i64>>("recipient_key_scope")? == Some(1i64); // KeyScope::INTERNAL
            let is_change: bool = row.get("is_change")?;
            let lock_expiry_height: Option<u32> = row.get("lock_expiry_height")?;
            let tx_trusted = row.get::<_, i64>("trust_status")? != 0;
            let max_shielding_input_height: Option<u32> = row.get("max_shielding_input_height")?;
            let shielding_inputs_trusted = row
                .get::<_, Option<i64>>("min_shielding_input_trust")?
                .is_none_or(|trust| trust != 0);
            let commitment_tree_position: Option<i64> = row.get("commitment_tree_position")?;
            let recipient_key_scope: Option<i64> = row.get("recipient_key_scope")?;

            // The backend treats a note or output equal to the marginal fee as uneconomic
            // when classifying that output alone. Legacy transparent account balances apply
            // the cutoff to a grouped sum, which the overlay restores below.
            let is_dust = value <= marginal_fee;
            let is_shielded = output_pool > 1; // sprout is unspendable, but can be upgraded just like transparent.
            let confirmations_met = if is_shielded {
                shielded_confirmations_met(
                    confirmations_policy,
                    fee_height,
                    output_pool,
                    recipient_key_scope,
                    mined_height,
                    tx_trusted,
                    max_shielding_input_height,
                    shielding_inputs_trusted,
                )
            } else {
                let required_confirmations = if is_internal {
                    u32::from(confirmations_policy.trusted())
                } else {
                    u32::from(confirmations_policy.untrusted())
                };
                mined_height.is_some_and(|height| {
                    height <= u32::from(fee_height).saturating_sub(required_confirmations)
                })
            };
            let locked = lock_expiry_height.is_some_and(|height| height >= u32::from(fee_height));
            // The library spends against the trusted anchor only. A settled witness height is
            // not enough: the pruning window, the pool checkpoint, and the witness region
            // through the anchor must also be scanned.
            let is_spendable = confirmations_met
                && is_shielded
                && !locked
                && match pool_spendability.get(&output_pool) {
                    Some(pool) => note_spendable_at_anchor(
                        &snapshot,
                        pool,
                        scanned_block,
                        witness_settled_height,
                        commitment_tree_position,
                    )?,
                    None => false,
                };

            if !is_change && mined_height.is_none() {
                balances.incoming += value;
                // Shielded dust stays per note. Transparent incoming dust is classified
                // from the backend groups after this pass.
                if is_dust && is_shielded {
                    balances.incoming_dust += value;
                }
            }

            if is_dust {
                if mined_height.is_some() {
                    balances.dust += value;
                    if is_shielded {
                        shielded_confirmed_dust += value;
                    }
                }
            } else {
                // Change keeps a spending fee while it is waiting to become spendable.
                // Income is charged only once the note can be spent, matching the fee field.
                if is_change || is_spendable {
                    balances.minimum_fees += marginal_fee;
                }

                if is_spendable {
                    balances.spendable += value;
                } else if let Some(height) = mined_height {
                    if is_change {
                        balances.immature_change += value;
                    } else {
                        balances.immature_income += value;
                        if !is_shielded {
                            transparent_confirmed_income += value;
                        }
                    }
                    if is_shielded {
                        confirmed_shielded_notes.push(ConfirmedShieldedNote {
                            value,
                            is_change,
                            spendable: is_spendable,
                            mined_height: height,
                        });
                    }
                } else {
                    // Unconfirmed
                }
            }
        }

        // Add the minimum fee for the receiving note,
        // but only if there exists notes to spend in the buckets that are covered by the minimum_fee.
        if balances.minimum_fees > 0 {
            balances.minimum_fees += marginal_fee; // The receiving note.

            if balances.minimum_fees < minimum_fee {
                balances.minimum_fees = minimum_fee;
            }
        }

        // librustzcash is coming around to having more of these balances themselves.
        // For those values that it can provide, consider them more reliable and override what we computed.
    }

    // Shielded anchors are absent for a wallet that never maintained note commitment trees.
    // The summary or snapshot still reports shielded `viewed_value`. A spending wallet prefers
    // the summary for the shielded split and keeps the legacy query's transparent figures.
    // A view-only wallet classifies transparent outputs from mined height directly, because the
    // library's pending and uneconomic buckets mix confirmed and unconfirmed funds.
    let mut overlaid_library_balance = None;
    if let Some(summary) = db.data.get_wallet_summary(confirmations_policy)? {
        let account_balance = *summary
            .account_balances()
            .get(account_uuid)
            .ok_or_else(|| Error::InvalidArgument("Account not found.".to_string()))?;
        overlay_library_balance(&mut balances, &account_balance, view_only);
        overlaid_library_balance = Some(account_balance);
    } else if let Some(wallet_snapshot) = db.data.get_wallet_snapshot(confirmations_policy)?
        && let Some(account_balance) = wallet_snapshot.account_balances().get(account_uuid)
    {
        overlay_library_balance(&mut balances, account_balance, view_only);
        overlaid_library_balance = Some(*account_balance);
    }
    // The overlay replaces immature change with the library's pending-confirmation total and
    // replaces dust with the library uneconomic total. Rebuild each confirmed shielded note
    // into the bucket that matches its own spendability, and restore transparent value that
    // the library groups above the uneconomic cutoff.
    if !view_only {
        if overlaid_library_balance.is_some() {
            place_confirmed_shielded_notes(
                &mut balances,
                &confirmed_shielded_notes,
                trusted_height,
            );
        }
        // The local pass records only transparent outputs that are individually above the
        // fee. Legacy outputs the backend groups above that fee return to immature income.
        let transparent = transparent_group_totals(
            &snapshot,
            network,
            account_uuid,
            confirmations_policy,
            marginal_fee,
            u32::from(fee_height),
        )?;
        if transparent.confirmed_income > transparent_confirmed_income {
            balances.immature_income += transparent.confirmed_income - transparent_confirmed_income;
        }
        // The library uneconomic total includes unmined notes. `dust` is confirmed funds only.
        balances.dust = shielded_confirmed_dust + transparent.confirmed_dust;
        balances.incoming_dust += transparent.unconfirmed_dust;
    }
    if view_only {
        add_view_only_transparent_outputs(
            &snapshot,
            config.network.into(),
            account_uuid,
            confirmations_policy,
            marginal_fee,
            u32::from(fee_height),
            &mut balances,
        )?;
    }
    snapshot.rollback()?;

    Ok(balances)
}

/// A confirmed shielded note whose principal is placed after the library overlay.
struct ConfirmedShieldedNote {
    value: u64,
    is_change: bool,
    spendable: bool,
    mined_height: u32,
}

/// Places each confirmed shielded note that the library does not treat as spendable.
///
/// Change that is still inside the trusted confirmation window stays in the library's
/// pending-confirmation total. Confirmed change that cannot be spent yet returns to
/// `immature_change`, and confirmed income that cannot be spent returns to `immature_income`.
fn place_confirmed_shielded_notes(
    balances: &mut UserBalances,
    notes: &[ConfirmedShieldedNote],
    trusted_height: u32,
) {
    let shielded_immature_income = notes
        .iter()
        .filter(|note| !note.spendable && !note.is_change)
        .map(|note| note.value)
        .sum::<u64>();
    let transparent_immature_income = balances
        .immature_income
        .saturating_sub(shielded_immature_income);
    balances.immature_income = transparent_immature_income;
    for note in notes {
        if note.spendable {
            continue;
        }
        if note.is_change {
            if note.mined_height <= trusted_height {
                balances.immature_change += note.value;
            }
        } else {
            balances.immature_income += note.value;
        }
    }
}

/// Pool-wide facts the backend requires before any note of that pool is spendable.
struct PoolSpendability {
    anchor: Option<u32>,
    prunable_window_scanned: bool,
    anchor_available: bool,
    shard_height: u8,
    shard_table: &'static str,
}

fn shielded_pool_spendability(
    conn: &Connection,
    target_height: BlockHeight,
    confirmations_policy: ConfirmationsPolicy,
    trusted_anchor: Option<BlockHeight>,
) -> Result<HashMap<u8, PoolSpendability>, Error> {
    let policy_anchor =
        u32::from(target_height).saturating_sub(u32::from(confirmations_policy.trusted()));
    let chain_tip = conn.query_row("SELECT MAX(block_range_end) FROM scan_queue", [], |row| {
        row.get::<_, Option<u32>>(0)
    })?;
    let prunable_window_scanned = match chain_tip {
        Some(end_exclusive) => {
            let chain_tip = end_exclusive.saturating_sub(1);
            let window_lower = chain_tip.saturating_sub(100).saturating_add(1);
            let upper = policy_anchor.min(chain_tip).saturating_add(1);
            conn.query_row(
                "SELECT NOT EXISTS(
                     SELECT 1 FROM scan_queue
                     WHERE block_range_start < ?1
                       AND block_range_end > ?2
                       AND priority > 10
                 )",
                (upper, window_lower),
                |row| row.get(0),
            )?
        }
        None => false,
    };
    let anchor = trusted_anchor.map(u32::from);
    let mut pools = HashMap::new();
    for (pool, shard_height, shard_table, checkpoint_table) in [
        (
            2u8,
            SAPLING_SHARD_HEIGHT,
            "sapling_tree_shards",
            "sapling_tree_checkpoints",
        ),
        (
            3u8,
            ORCHARD_SHARD_HEIGHT,
            "orchard_tree_shards",
            "orchard_tree_checkpoints",
        ),
        (
            4u8,
            IRONWOOD_SHARD_HEIGHT,
            "ironwood_tree_shards",
            "ironwood_tree_checkpoints",
        ),
    ] {
        let anchor_available = match anchor {
            Some(anchor) => conn.query_row(
                &format!(
                    "SELECT EXISTS(SELECT 1 FROM {checkpoint_table} WHERE checkpoint_id = ?1)"
                ),
                [anchor],
                |row| row.get(0),
            )?,
            None => false,
        };
        pools.insert(
            pool,
            PoolSpendability {
                anchor,
                prunable_window_scanned,
                anchor_available,
                shard_height,
                shard_table,
            },
        );
    }
    Ok(pools)
}

#[allow(clippy::too_many_arguments)]
fn shielded_confirmations_met(
    confirmations_policy: ConfirmationsPolicy,
    target_height: BlockHeight,
    output_pool: u8,
    recipient_key_scope: Option<i64>,
    mined_height: Option<u32>,
    tx_trusted: bool,
    max_shielding_input_height: Option<u32>,
    shielding_inputs_trusted: bool,
) -> bool {
    let protocol = match output_pool {
        2 => ShieldedPool::Sapling,
        3 => ShieldedPool::Orchard,
        4 => ShieldedPool::Ironwood,
        _ => return false,
    };
    let scope = match recipient_key_scope {
        Some(0) => Some(Scope::External),
        Some(1) => Some(Scope::Internal),
        _ => None,
    };
    confirmations_policy.confirmations_until_spendable(
        TargetHeight::from(target_height),
        SpendPurpose::Payment,
        PoolType::Shielded(protocol),
        scope,
        mined_height.map(BlockHeight::from_u32),
        tx_trusted,
        false,
        max_shielding_input_height.map(BlockHeight::from_u32),
        shielding_inputs_trusted,
    ) == 0
}

fn note_spendable_at_anchor(
    conn: &Connection,
    pool: &PoolSpendability,
    scanned_block: Option<u32>,
    witness_settled_height: Option<u32>,
    commitment_tree_position: Option<i64>,
) -> Result<bool, Error> {
    let (Some(anchor), Some(settled), Some(block)) =
        (pool.anchor, witness_settled_height, scanned_block)
    else {
        return Ok(false);
    };
    if !pool.prunable_window_scanned || !pool.anchor_available || block > anchor {
        return Ok(false);
    }
    // The witness region ends at or before the anchor. A witness settled through the
    // anchor is therefore settled through that region, and the shard lookup is unnecessary.
    if settled >= anchor {
        return Ok(true);
    }
    let shard_end = match commitment_tree_position {
        Some(position) => {
            let shard_index = position >> pool.shard_height;
            conn.query_row(
                &format!(
                    "SELECT subtree_end_height FROM {} WHERE shard_index = ?1",
                    pool.shard_table
                ),
                [shard_index],
                |row| row.get::<_, Option<u32>>(0),
            )
            .optional()?
            .flatten()
        }
        None => None,
    };
    let region_end = shard_end.map_or(anchor, |end| end.min(anchor));
    if settled >= region_end {
        return Ok(true);
    }
    let gap = conn.query_row(
        "SELECT EXISTS(
             SELECT 1 FROM scan_queue
             WHERE priority > 10
               AND block_range_end > ?1
               AND block_range_start <= ?2
         )",
        (settled.saturating_add(1), region_end),
        |row| row.get::<_, bool>(0),
    )?;
    Ok(!gap)
}

/// One unspent transparent output and the facts the backend uses to group it.
struct TransparentBalanceOutput {
    mined_height: Option<u32>,
    value: u64,
    lock_expiry_height: Option<u32>,
    coin_kind: i64,
    is_coinbase: bool,
    is_mature: bool,
    payment_confirmations_met: bool,
    is_change: bool,
}

/// Legacy outputs share a balance group when these backend facts match.
type TransparentBalanceGroup = (Option<u32>, i64, bool, bool, bool, bool);

fn load_transparent_balance_outputs(
    conn: &Connection,
    network: Network,
    account_uuid: &AccountUuid,
    confirmations_policy: ConfirmationsPolicy,
    target_height: u32,
) -> Result<Vec<TransparentBalanceOutput>, Error> {
    let sql = get_unspent_transparent_by_mined_height_sql(&expiry_delta_sql(&network));
    let mut query = conn.prepare(&sql)?;
    let mut rows = query.query(named_params! {
        ":account_uuid": account_uuid.expose_uuid(),
        ":target_height": target_height,
    })?;
    let mut outputs = Vec::new();
    while let Some(row) = rows.next()? {
        let mined_height: Option<u32> = row.get(0)?;
        let value = u64::try_from(row.get::<_, i64>(1)?).map_err(|_| {
            Error::InvalidArgument("Transparent output value is negative.".to_string())
        })?;
        let key_scope: Option<i64> = row.get(7)?;
        let sent_by_wallet_to_self: bool = row.get(8)?;
        let is_change = key_scope == Some(1) || sent_by_wallet_to_self;
        let scope = match key_scope {
            Some(0) => Some(Scope::External),
            Some(1) => Some(Scope::Internal),
            _ => None,
        };
        let payment_confirmations_met = confirmations_policy.confirmations_until_spendable(
            TargetHeight::from(BlockHeight::from_u32(target_height)),
            SpendPurpose::Payment,
            PoolType::Transparent,
            scope,
            mined_height.map(BlockHeight::from_u32),
            row.get::<_, i64>(6)? != 0,
            sent_by_wallet_to_self,
            None,
            false,
        ) == 0;
        outputs.push(TransparentBalanceOutput {
            mined_height,
            value,
            lock_expiry_height: row.get(2)?,
            coin_kind: row.get(3)?,
            is_coinbase: row.get(4)?,
            is_mature: row.get(5)?,
            payment_confirmations_met,
            is_change,
        });
    }
    Ok(outputs)
}

fn transparent_group_key(output: &TransparentBalanceOutput) -> TransparentBalanceGroup {
    (
        output.lock_expiry_height,
        output.coin_kind,
        output.is_coinbase,
        output.is_mature,
        output.payment_confirmations_met,
        output.is_change,
    )
}

fn legacy_group_totals(
    outputs: &[TransparentBalanceOutput],
) -> HashMap<TransparentBalanceGroup, u64> {
    let mut groups = HashMap::new();
    for output in outputs {
        if output.coin_kind == 1 {
            continue;
        }
        *groups.entry(transparent_group_key(output)).or_insert(0) += output.value;
    }
    groups
}

/// Transparent totals after the backend's grouped uneconomic cutoff.
struct TransparentGroupTotals {
    confirmed_income: u64,
    confirmed_dust: u64,
    unconfirmed_dust: u64,
}

/// Classifies transparent outputs with the backend's grouped cutoff.
///
/// Legacy outputs use the grouped sum, including unconfirmed outputs that share the group.
/// Post-quantum coins use their own value.
fn transparent_group_totals(
    conn: &Connection,
    network: Network,
    account_uuid: &AccountUuid,
    confirmations_policy: ConfirmationsPolicy,
    marginal_fee: u64,
    target_height: u32,
) -> Result<TransparentGroupTotals, Error> {
    let outputs = load_transparent_balance_outputs(
        conn,
        network,
        account_uuid,
        confirmations_policy,
        target_height,
    )?;
    let groups = legacy_group_totals(&outputs);
    let mut totals = TransparentGroupTotals {
        confirmed_income: 0,
        confirmed_dust: 0,
        unconfirmed_dust: 0,
    };
    for output in &outputs {
        let economic = if output.coin_kind == 1 {
            output.value > marginal_fee
        } else {
            groups
                .get(&transparent_group_key(output))
                .is_some_and(|total| *total > marginal_fee)
        };
        if output.mined_height.is_none() {
            if !economic {
                totals.unconfirmed_dust += output.value;
            }
        } else if economic {
            totals.confirmed_income += output.value;
        } else {
            totals.confirmed_dust += output.value;
        }
    }
    Ok(totals)
}

/// Classifies unspent transparent outputs without a shielded anchor.
///
/// Mined outputs, including those still waiting for confirmations or coinbase maturity, count
/// toward the main balance (`immature_income`, or `dust` when they are below the marginal fee).
/// Unmined outputs count as incoming, and unmined dust also counts as `incoming_dust`.
fn add_view_only_transparent_outputs(
    conn: &Connection,
    network: Network,
    account_uuid: &AccountUuid,
    confirmations_policy: ConfirmationsPolicy,
    marginal_fee: u64,
    target_height: u32,
    balances: &mut UserBalances,
) -> Result<(), Error> {
    let outputs = load_transparent_balance_outputs(
        conn,
        network,
        account_uuid,
        confirmations_policy,
        target_height,
    )?;
    let groups = legacy_group_totals(&outputs);
    for output in outputs {
        let economic = if output.coin_kind == 1 {
            output.value > marginal_fee
        } else {
            groups
                .get(&transparent_group_key(&output))
                .is_some_and(|total| *total > marginal_fee)
        };
        if output.mined_height.is_none() {
            balances.incoming += output.value;
            if !economic {
                balances.incoming_dust += output.value;
            }
        } else if economic {
            balances.immature_income += output.value;
        } else {
            balances.dust += output.value;
        }
    }
    Ok(())
}

/// Returns the exclusive chain tip from the scan queue, matching librustzcash's spend queries.
fn query_target_height(conn: &Connection) -> Result<u32, Error> {
    Ok(conn.query_row(
        "SELECT COALESCE(MAX(block_range_end), 1) FROM scan_queue",
        [],
        |row| row.get(0),
    )?)
}

/// SQL expression for the default expiry delta at `transactions.min_observed_height`.
///
/// This follows `zcash_client_sqlite`'s `default_tx_expiry_delta_sql`: the delta changes
/// only when a network upgrade selects a different [`default_tx_expiry_delta`].
pub(crate) fn expiry_delta_sql(network: &Network) -> String {
    let mut activation_heights = UPGRADES_IN_ORDER
        .iter()
        .filter_map(|upgrade| network.activation_height(*upgrade))
        .collect::<Vec<_>>();
    activation_heights.sort();
    activation_heights.dedup();

    let mut current_delta = default_tx_expiry_delta(BranchId::Sprout);
    let mut delta_changes = Vec::new();
    for activation_height in activation_heights {
        let delta = default_tx_expiry_delta(BranchId::for_height(network, activation_height));
        if delta != current_delta {
            delta_changes.push((activation_height, delta));
            current_delta = delta;
        }
    }

    if delta_changes.is_empty() {
        return current_delta.to_string();
    }

    let arms = delta_changes
        .iter()
        .rev()
        .map(|(activation_height, delta)| {
            format!(
                "WHEN stx.min_observed_height >= {} THEN {delta}",
                u32::from(*activation_height)
            )
        })
        .collect::<Vec<_>>()
        .join(" ");
    let base = default_tx_expiry_delta(BranchId::Sprout);
    format!("(CASE {arms} ELSE {base} END)")
}

/// Adds one transparent output to the user-facing buckets.
#[cfg(test)]
fn note_transparent_output(
    balances: &mut UserBalances,
    mined_height: Option<u32>,
    value: u64,
    marginal_fee: u64,
) {
    let is_dust = value <= marginal_fee;
    if mined_height.is_none() {
        balances.incoming += value;
        if is_dust {
            balances.incoming_dust += value;
        }
    } else if is_dust {
        balances.dust += value;
    } else {
        balances.immature_income += value;
    }
}

/// Copies shielded library balance buckets into the user-facing totals.
///
/// A spending wallet keeps the legacy query's incoming and immature-income figures and
/// replaces the shielded spendable, change, and dust totals with the summary. A view-only
/// wallet clears those spending buckets. Its shielded notes are only `viewed`. Transparent
/// outputs are added separately from mined height, not from these aggregate buckets.
fn overlay_library_balance(
    balances: &mut UserBalances,
    account_balance: &AccountBalance,
    view_only: bool,
) {
    if view_only {
        balances.spendable = 0;
        balances.minimum_fees = 0;
        balances.immature_change = 0;
        balances.immature_income = 0;
        balances.incoming = 0;
        balances.incoming_dust = 0;
        balances.dust = 0;
        balances.viewed = viewed_zatoshis(account_balance);
    } else {
        balances.spendable = account_balance.spendable_value().into_u64();
        balances.immature_change = account_balance.change_pending_confirmation().into_u64();
        balances.dust = account_balance.uneconomic_value().into_u64();
        balances.viewed = viewed_zatoshis(account_balance);
    }
}

/// Sum of [`Balance::viewed_value`](zcash_client_backend::data_api::Balance::viewed_value) across pools.
fn viewed_zatoshis(balance: &AccountBalance) -> u64 {
    (balance.sapling_balance().viewed_value()
        + balance.orchard_balance().viewed_value()
        + balance.ironwood_balance().viewed_value()
        + balance.unshielded_regular_balance().viewed_value()
        + balance.unshielded_coinbase_balance().viewed_value())
    .expect("viewed balance cannot overflow MAX_MONEY")
    .into_u64()
}

#[cfg(test)]
mod tests {
    use matches::assert_matches;

    use crate::test_constants::setup_test;

    use super::*;

    #[tokio_shared_rt::test(flavor = "multi_thread")]
    async fn test_get_birthday_heights() {
        let mut setup = setup_test().await;
        let (_, _, account_id, _) = setup.create_account().await.unwrap();
        let heights = get_birthday_heights(setup.db_init, &account_id).unwrap();
        assert_matches!(heights.birthday_height, None);
        assert_ne!(heights.original_birthday_height, 0);
        assert_matches!(heights.rebirth_height, None);
    }

    #[tokio_shared_rt::test(flavor = "multi_thread")]
    async fn test_get_user_balances() {
        let mut setup = setup_test().await;
        let (_, _, account_id, _) = setup.create_account().await.unwrap();
        setup.sync().await;

        let balances =
            get_user_balances(&setup.db_init, &account_id, ConfirmationsPolicy::default()).unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.viewed, 0);
    }

    #[test]
    fn view_only_overlay_keeps_shielded_notes_out_of_spending_buckets() {
        use zcash_protocol::value::{BalanceError, Zatoshis};

        let mut account = AccountBalance::ZERO;
        account
            .with_sapling_balance_mut::<(), BalanceError>(|balance| {
                balance.add_viewed_value(Zatoshis::from_u64(50_000_000).unwrap())?;
                Ok(())
            })
            .unwrap();
        let mut balances = UserBalances {
            spendable: 50_000_000,
            minimum_fees: 10_000,
            immature_income: 50_000_000,
            ..UserBalances::default()
        };
        overlay_library_balance(&mut balances, &account, true);
        let marginal_fee = 10_000;
        note_transparent_output(&mut balances, Some(1), 25_000_000, marginal_fee);
        note_transparent_output(&mut balances, Some(2), 1_000, marginal_fee);
        note_transparent_output(&mut balances, None, 4_000_000, marginal_fee);
        note_transparent_output(&mut balances, None, 500, marginal_fee);

        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.minimum_fees, 0);
        assert_eq!(balances.viewed, 50_000_000);
        // Mined value, including outputs that have not reached the confirmation target.
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.dust, 1_000);
        assert_eq!(balances.incoming, 4_000_500);
        assert_eq!(balances.incoming_dust, 500);
    }

    /// Confirmed transparent funds stay in the user-facing balance while a spending wallet
    /// has no shielded anchor, which happens during catch-up on the upgraded backend.
    #[test]
    fn spending_balance_keeps_confirmed_funds_without_an_anchor() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, WalletRead, WalletWrite,
        };
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        assert!(
            db.data
                .get_target_and_anchor_heights(ConfirmationsPolicy::default().trusted())
                .unwrap()
                .is_none()
        );
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        // Transparent discovery can record `mined_height` before the matching block row exists,
        // which leaves `transactions.block` NULL.
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x11; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO transparent_received_outputs
                (transaction_id, output_index, account_id, address, script, value_zat, address_id)
             VALUES (?1, 0, ?2, ?3, X'51', 25000000, ?4)",
            (tx_id, account_row, &address, address_id),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.incoming, 0);
    }

    /// Confirmed shielded change stays in the main balance when catch-up has no anchor.
    /// Change that is still inside the trusted confirmation window stays pending once.
    #[test]
    fn spending_balance_keeps_confirmed_change_without_an_anchor() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, WalletRead, WalletWrite,
        };
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        assert!(
            db.data
                .get_target_and_anchor_heights(ConfirmationsPolicy::default().trusted())
                .unwrap()
                .is_none()
        );
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();

        let insert_change = |txid_byte: u8, mined_height: u32, value: i64, action_index: i64| {
            let tx_id: i64 = conn
                .query_row(
                    "INSERT INTO transactions (txid, mined_height, min_observed_height)
                     VALUES (?1, ?2, ?2) RETURNING id_tx",
                    (vec![txid_byte; 32], mined_height),
                    |row| row.get(0),
                )
                .unwrap();
            conn.execute(
                "INSERT INTO orchard_received_notes
                    (transaction_id, action_index, account_id, diversifier, value,
                     rho, rseed, is_change, memo, recipient_key_scope)
                 VALUES (?1, ?2, ?3, zeroblob(11), ?4, zeroblob(32), zeroblob(32), 1, X'F6', 1)",
                (tx_id, action_index, account_row, value),
            )
            .unwrap();
            conn.execute(
                "INSERT INTO sent_notes
                    (transaction_id, output_pool, output_index, from_account_id,
                     to_account_id, value, memo)
                 VALUES (?1, 3, ?2, ?3, ?3, ?4, X'F6')",
                (tx_id, action_index, account_row, value),
            )
            .unwrap();
        };
        // Height 10 is past the default trusted depth at target height 100.
        insert_change(0x21, 10, 25_000_000, 0);
        // Height 99 is still inside that window, so the library reports it as pending change.
        insert_change(0x22, 99, 8_000_000, 0);
        drop(conn);

        let account_balance = if let Some(summary) = db
            .data
            .get_wallet_summary(ConfirmationsPolicy::default())
            .unwrap()
        {
            *summary
                .account_balances()
                .get(&account.id())
                .expect("account balance")
        } else {
            *db.data
                .get_wallet_snapshot(ConfirmationsPolicy::default())
                .unwrap()
                .expect("spending wallet snapshot")
                .account_balances()
                .get(&account.id())
                .expect("account balance")
        };
        assert_eq!(account_balance.spendable_value().into_u64(), 0);
        assert_eq!(
            account_balance.change_pending_confirmation().into_u64(),
            8_000_000
        );
        assert_eq!(
            account_balance.value_pending_spendability().into_u64(),
            25_000_000
        );

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 33_000_000);
        assert_eq!(balances.incoming, 0);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// A shielded change note equal to the marginal fee is uneconomic, so it is dust rather
    /// than immature change that still carries a spending fee.
    #[test]
    fn spending_balance_treats_marginal_fee_change_as_dust() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x31; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), ?3, zeroblob(32), zeroblob(32), 1, X'F6', 1)",
            (tx_id, account_row, marginal_fee as i64),
        )
        .unwrap();
        drop(conn);

        let account_balance = db
            .data
            .get_wallet_snapshot(ConfirmationsPolicy::default())
            .unwrap()
            .expect("spending wallet snapshot")
            .account_balances()
            .get(&account.id())
            .copied()
            .expect("account balance");
        assert_eq!(account_balance.uneconomic_value().into_u64(), marginal_fee);
        assert_eq!(account_balance.change_pending_confirmation().into_u64(), 0);
        assert_eq!(account_balance.value_pending_spendability().into_u64(), 0);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 0);
        assert_eq!(balances.dust, marginal_fee);
        assert_eq!(balances.minimum_fees, 0);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// A self-payment to an external shielded receiver is income, not change, even when the
    /// sending account is this account.
    #[test]
    fn spending_balance_keeps_external_self_payment_as_income() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        assert!(
            db.data
                .get_target_and_anchor_heights(ConfirmationsPolicy::default().trusted())
                .unwrap()
                .is_none()
        );
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        // Height 99 is still inside the trusted confirmation window at target height 100.
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 99, 99) RETURNING id_tx",
                [vec![0x41; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (tx_id, account_row),
        )
        .unwrap();
        conn.execute(
            "INSERT INTO sent_notes
                (transaction_id, output_pool, output_index, from_account_id,
                 to_account_id, value, memo)
             VALUES (?1, 3, 0, ?2, ?2, 25000000, X'F6')",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 0);
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.incoming, 0);
    }

    /// An external shielded receipt stays immature when only the untrusted anchor exists.
    #[test]
    fn spending_balance_keeps_external_receipt_when_trusted_anchor_is_missing() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, WalletRead, WalletWrite,
        };
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 91, 10);
             INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (91, 100, 20);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (90);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (90);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (90);
             INSERT INTO blocks (height, hash, time, sapling_tree)
             VALUES (80, zeroblob(32), 1000, X'000000');",
        )
        .unwrap();
        let policy = ConfirmationsPolicy::default();
        assert!(
            db.data
                .get_target_and_anchor_heights(policy.trusted())
                .unwrap()
                .is_none()
        );
        assert_eq!(
            db.data
                .get_target_and_anchor_heights(policy.untrusted())
                .unwrap()
                .map(|(_, anchor)| u32::from(anchor)),
            Some(90)
        );
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, block, mined_height, min_observed_height)
                 VALUES (?1, 80, 80, 80) RETURNING id_tx",
                [vec![0x51; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope, witness_settled_height)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0, 90)",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            policy,
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.immature_change, 0);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// A mined shielded receipt without a scanned block or witness stays immature even when
    /// a spending anchor is available.
    #[test]
    fn spending_balance_keeps_unscanned_shielded_receipt_immature_with_an_anchor() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, WalletRead, WalletWrite,
        };
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (97);",
        )
        .unwrap();
        let policy = ConfirmationsPolicy::default();
        assert_eq!(
            db.data
                .get_target_and_anchor_heights(policy.trusted())
                .unwrap()
                .map(|(_, anchor)| u32::from(anchor)),
            Some(97)
        );
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        // Discovery can record the mined height before the block is scanned, which leaves
        // `transactions.block` and the note witness unset.
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x61; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let account_balance = db
            .data
            .get_wallet_snapshot(ConfirmationsPolicy::default())
            .unwrap()
            .expect("spending wallet snapshot")
            .account_balances()
            .get(&account.id())
            .copied()
            .expect("account balance");
        assert_eq!(account_balance.spendable_value().into_u64(), 0);
        assert_eq!(
            account_balance.value_pending_spendability().into_u64(),
            25_000_000
        );

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            policy,
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.incoming, 0);
        assert_eq!(balances.minimum_fees, 0);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// An unmined spend that has expired does not keep the transparent output out of the balance.
    /// A mined spend, and an unexpired unmined spend, still do.
    #[test]
    fn view_only_transparent_balance_ignores_expired_spends() {
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, AccountPurpose, WalletWrite,
        };
        use zcash_client_backend::keys::UnifiedSpendingKey;
        use zcash_primitives::block::BlockHash;
        use zcash_protocol::consensus::BlockHeight;

        use super::Db;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let mut db = Db::init(wallet_dir.join("wallet.sqlite"), network).unwrap();
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let ufvk = UnifiedSpendingKey::from_seed(&network, &[0x66; 32], zip32::AccountId::ZERO)
            .unwrap()
            .to_unified_full_viewing_key();
        let account = db
            .data
            .import_account_ufvk("view", &ufvk, &birthday, AccountPurpose::ViewOnly, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();

        let mut txid = [0u8; 32];
        let mut insert_tx = |mined: Option<i64>, expiry: Option<i64>| {
            txid[0] = txid[0].wrapping_add(1);
            conn.query_row(
                "INSERT INTO transactions (txid, mined_height, expiry_height, min_observed_height)
                 VALUES (?1, ?2, ?3, 10) RETURNING id_tx",
                (txid.to_vec(), mined, expiry),
                |row| row.get(0),
            )
            .unwrap()
        };
        let insert_output = |tx_id: i64, index: i64, value: i64| {
            conn.query_row(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, ?2, ?3, ?4, X'51', ?5, ?6)
                 RETURNING id",
                (tx_id, index, account_row, &address, value, address_id),
                |row| row.get(0),
            )
            .unwrap()
        };
        let link_spend = |output_id: i64, spend_tx: i64| {
            conn.execute(
                "INSERT INTO transparent_received_output_spends
                    (transparent_received_output_id, transaction_id) VALUES (?1, ?2)",
                (output_id, spend_tx),
            )
            .unwrap();
        };

        let received = insert_tx(Some(10), None);
        let expired_output = insert_output(received, 0, 25_000_000);
        let active_output = insert_output(received, 1, 8_000_000);
        let dust_output = insert_output(received, 2, 1_000);
        let unmined = insert_tx(None, Some(200));
        insert_output(unmined, 0, 4_000_000);

        link_spend(expired_output, insert_tx(None, Some(40)));
        link_spend(active_output, insert_tx(None, Some(150)));
        let _ = dust_output;

        let mut balances = UserBalances::default();
        add_view_only_transparent_outputs(
            &conn,
            network,
            &account.id(),
            ConfirmationsPolicy::default(),
            10_000,
            100,
            &mut balances,
        )
        .unwrap();
        // The confirmed 25,000,000 and 1,000 outputs share one legacy balance group, so the
        // backend classifies their sum as economic rather than treating the smaller output as dust.
        assert_eq!(balances.immature_income, 25_001_000);
        assert_eq!(balances.dust, 0);
        assert_eq!(balances.incoming, 4_000_000);
        assert_eq!(balances.incoming_dust, 0);
    }

    /// Two confirmed legacy outputs that are each equal to the marginal fee stay visible,
    /// because the backend classifies their grouped sum as economic.
    #[test]
    fn spending_balance_keeps_grouped_transparent_marginal_fee_outputs() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x71; 32]],
                |row| row.get(0),
            )
            .unwrap();
        for output_index in 0..2 {
            conn.execute(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, ?2, ?3, ?4, X'51', ?5, ?6)",
                (
                    tx_id,
                    output_index,
                    account_row,
                    &address,
                    marginal_fee as i64,
                    address_id,
                ),
            )
            .unwrap();
        }
        drop(conn);

        let account_balance = db
            .data
            .get_wallet_snapshot(ConfirmationsPolicy::default())
            .unwrap()
            .expect("spending wallet snapshot")
            .account_balances()
            .get(&account.id())
            .copied()
            .expect("account balance");
        assert_eq!(account_balance.uneconomic_value().into_u64(), 0);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 2 * marginal_fee);
        assert_eq!(balances.dust, 0);
        assert_eq!(balances.incoming, 0);
    }

    /// A mined shielded receipt that is not yet spendable does not add a spending fee.
    #[test]
    fn spending_balance_omits_fees_for_unscanned_shielded_receipt() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (97);",
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x81; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), ?3, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (tx_id, account_row, (marginal_fee + 1) as i64),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, marginal_fee + 1);
        assert_eq!(balances.minimum_fees, 0);
        assert_eq!(balances.incoming, 0);
    }

    /// Expired unmined receipts stay out of the balance while catch-up has no anchor.
    #[test]
    fn spending_balance_ignores_expired_unmined_receipts_without_an_anchor() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let income_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                 VALUES (?1, 40, 10) RETURNING id_tx",
                [vec![0x91; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (income_tx, account_row),
        )
        .unwrap();
        let change_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                 VALUES (?1, 40, 10) RETURNING id_tx",
                [vec![0x92; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 8000000, zeroblob(32), zeroblob(32), 1, X'F6', 1)",
            (change_tx, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 0);
        assert_eq!(balances.immature_income, 0);
        assert_eq!(balances.incoming, 0);
        assert_eq!(balances.minimum_fees, 0);
    }

    /// A mempool observation stored with mined height 0 stays incoming.
    #[test]
    fn spending_balance_treats_mempool_height_zero_as_incoming() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, expiry_height, min_observed_height)
                 VALUES (?1, 0, 200, 0) RETURNING id_tx",
                [vec![0xa1; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 0);
        assert_eq!(balances.incoming, 25_000_000);
        assert_eq!(balances.dust, 0);
    }

    /// Income and change keep their own buckets when only one of them is spendable.
    #[test]
    fn spending_balance_reconciles_mixed_income_and_change_spendability() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO blocks (height, hash, time, sapling_tree)
             VALUES (10, zeroblob(32), 1000, X'000000');",
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();

        let insert_note = |txid_byte: u8,
                           value: i64,
                           is_change: i64,
                           scope: i64,
                           witness: Option<i64>| {
            let tx_id: i64 = conn
                .query_row(
                    "INSERT INTO transactions (txid, block, mined_height, min_observed_height)
                     VALUES (?1, 10, 10, 10) RETURNING id_tx",
                    [vec![txid_byte; 32]],
                    |row| row.get(0),
                )
                .unwrap();
            conn.execute(
                "INSERT INTO orchard_received_notes
                    (transaction_id, action_index, account_id, diversifier, value,
                     rho, rseed, is_change, memo, recipient_key_scope, witness_settled_height)
                 VALUES (?1, 0, ?2, zeroblob(11), ?3, zeroblob(32), zeroblob(32), ?4, X'F6', ?5, ?6)",
                (tx_id, account_row, value, is_change, scope, witness),
            )
            .unwrap();
        };

        // Spendable income, confirmed change that still has no witness.
        insert_note(0xb1, 25_000_000, 0, 0, Some(97));
        insert_note(0xb2, 8_000_000, 1, 1, None);
        let config = DbInit {
            data_file: data_file.clone().into_os_string().into_string().unwrap(),
            network: network.into(),
        };
        let balances =
            get_user_balances(&config, &account.id(), ConfirmationsPolicy::default()).unwrap();
        assert_eq!(balances.spendable, 25_000_000);
        assert_eq!(balances.immature_change, 8_000_000);
        assert_eq!(balances.immature_income, 0);

        conn.execute("DELETE FROM orchard_received_notes", [])
            .unwrap();
        conn.execute("DELETE FROM transactions", []).unwrap();

        // Spendable change, confirmed income that still has no witness.
        insert_note(0xb3, 8_000_000, 1, 1, Some(97));
        insert_note(0xb4, 25_000_000, 0, 0, None);
        drop(conn);
        let balances =
            get_user_balances(&config, &account.id(), ConfirmationsPolicy::default()).unwrap();
        assert_eq!(balances.spendable, 8_000_000);
        assert_eq!(balances.immature_income, 25_000_000);
        assert_eq!(balances.immature_change, 0);
    }

    /// A legacy mempool change row stored at height 0 stays visible after the overlay.
    #[test]
    fn spending_balance_keeps_height_zero_change_visible() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, expiry_height, min_observed_height)
                 VALUES (?1, 0, 200, 0) RETURNING id_tx",
                [vec![0xa2; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 1, X'F6', 1)",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 25_000_000);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// Confirmed marginal-fee outputs stay visible when an unconfirmed dust receipt is also present.
    #[test]
    fn spending_balance_keeps_grouped_outputs_beside_unconfirmed_dust() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        let confirmed_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x72; 32]],
                |row| row.get(0),
            )
            .unwrap();
        for output_index in 0..2 {
            conn.execute(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, ?2, ?3, ?4, X'51', ?5, ?6)",
                (
                    confirmed_tx,
                    output_index,
                    account_row,
                    &address,
                    marginal_fee as i64,
                    address_id,
                ),
            )
            .unwrap();
        }
        let unconfirmed_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                 VALUES (?1, 200, 90) RETURNING id_tx",
                [vec![0x73; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO transparent_received_outputs
                (transaction_id, output_index, account_id, address, script, value_zat, address_id)
             VALUES (?1, 0, ?2, ?3, X'51', 1000, ?4)",
            (unconfirmed_tx, account_row, &address, address_id),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.immature_income, 2 * marginal_fee);
        assert_eq!(balances.incoming, 1000);
    }

    /// A settled witness does not make a note spendable while a scan gap remains below the anchor.
    #[test]
    fn spending_balance_keeps_note_immature_when_witness_region_has_a_gap() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, WalletRead, WalletWrite,
        };
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        // The pruning window sits near the tip. A gap below that window can leave the anchor
        // available while the note's witness region is still unscanned.
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 60, 10);
             INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (60, 90, 20);
             INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (90, 301, 10);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (298);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (298);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (298);
             INSERT INTO blocks (height, hash, time, sapling_tree)
             VALUES (10, zeroblob(32), 1000, X'000000');",
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, block, mined_height, min_observed_height)
                 VALUES (?1, 10, 10, 10) RETURNING id_tx",
                [vec![0xc1; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope, witness_settled_height)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 0, X'F6', 0, 50)",
            (tx_id, account_row),
        )
        .unwrap();
        drop(conn);

        let policy = ConfirmationsPolicy::default();
        assert_eq!(
            db.data
                .get_target_and_anchor_heights(policy.trusted())
                .unwrap()
                .map(|(_, anchor)| u32::from(anchor)),
            Some(298)
        );
        let snapshot = db
            .data
            .get_wallet_snapshot(policy)
            .unwrap()
            .expect("spending wallet snapshot");
        let account_balance = snapshot
            .account_balances()
            .get(&account.id())
            .expect("account balance");
        assert_eq!(account_balance.spendable_value().into_u64(), 0);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            policy,
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_income, 25_000_000);
        assert!(
            balances.spendable + balances.immature_change + balances.immature_income
                >= balances.minimum_fees
        );
    }

    /// An internal shielding note waits for its transparent inputs, not only the shielding height.
    #[test]
    fn spending_balance_waits_for_untrusted_shielding_inputs() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute_batch(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10);
             INSERT INTO sapling_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO orchard_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO ironwood_tree_checkpoints (checkpoint_id) VALUES (97);
             INSERT INTO blocks (height, hash, time, sapling_tree)
             VALUES (90, zeroblob(32), 1000, X'000000');",
        )
        .unwrap();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        let input_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height, trust_status)
                 VALUES (?1, 95, 95, 0) RETURNING id_tx",
                [vec![0xd1; 32]],
                |row| row.get(0),
            )
            .unwrap();
        let output_id: i64 = conn
            .query_row(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, 0, ?2, ?3, X'51', 30000000, ?4) RETURNING id",
                (input_tx, account_row, &address, address_id),
                |row| row.get(0),
            )
            .unwrap();
        let shield_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, block, mined_height, min_observed_height, trust_status)
                 VALUES (?1, 90, 90, 90, 0) RETURNING id_tx",
                [vec![0xd2; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO transparent_received_output_spends
                (transparent_received_output_id, transaction_id) VALUES (?1, ?2)",
            (output_id, shield_tx),
        )
        .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope, witness_settled_height)
             VALUES (?1, 0, ?2, zeroblob(11), 25000000, zeroblob(32), zeroblob(32), 1, X'F6', 1, 97)",
            (shield_tx, account_row),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.spendable, 0);
        assert_eq!(balances.immature_change, 25_000_000);
    }

    /// Confirmed outputs that have not reached the same confirmation depth stay in separate
    /// legacy groups, so two marginal-fee receipts are dust until each group is economic.
    #[test]
    fn view_only_transparent_balance_separates_confirmation_groups() {
        use zcash_client_backend::data_api::{
            Account as _, AccountBirthday, AccountPurpose, WalletWrite,
        };
        use zcash_client_backend::keys::UnifiedSpendingKey;
        use zcash_primitives::block::BlockHash;
        use zcash_protocol::consensus::BlockHeight;

        use super::Db;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let mut db = Db::init(wallet_dir.join("wallet.sqlite"), network).unwrap();
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let ufvk = UnifiedSpendingKey::from_seed(&network, &[0x67; 32], zip32::AccountId::ZERO)
            .unwrap()
            .to_unified_full_viewing_key();
        let account = db
            .data
            .import_account_ufvk("view", &ufvk, &birthday, AccountPurpose::ViewOnly, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 300, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(300))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        for (txid_byte, mined_height) in [(0x81u8, 205u32), (0x82, 299)] {
            let tx_id: i64 = conn
                .query_row(
                    "INSERT INTO transactions (txid, mined_height, min_observed_height, trust_status)
                     VALUES (?1, ?2, ?2, 0) RETURNING id_tx",
                    (vec![txid_byte; 32], mined_height),
                    |row| row.get(0),
                )
                .unwrap();
            conn.execute(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, 0, ?2, ?3, X'51', ?4, ?5)",
                (
                    tx_id,
                    account_row,
                    &address,
                    marginal_fee as i64,
                    address_id,
                ),
            )
            .unwrap();
        }

        let mut balances = UserBalances::default();
        add_view_only_transparent_outputs(
            &conn,
            network,
            &account.id(),
            ConfirmationsPolicy::default(),
            marginal_fee,
            300,
            &mut balances,
        )
        .unwrap();
        assert_eq!(balances.immature_income, 0);
        assert_eq!(balances.dust, 2 * marginal_fee);
    }

    /// Confirmed dust stays dust when unconfirmed outputs are individually at the fee but
    /// economic only as a group.
    #[test]
    fn spending_balance_keeps_confirmed_dust_beside_grouped_unconfirmed_outputs() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        let confirmed_tx: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, mined_height, min_observed_height)
                 VALUES (?1, 10, 10) RETURNING id_tx",
                [vec![0x83; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO transparent_received_outputs
                (transaction_id, output_index, account_id, address, script, value_zat, address_id)
             VALUES (?1, 0, ?2, ?3, X'51', 2000, ?4)",
            (confirmed_tx, account_row, &address, address_id),
        )
        .unwrap();
        for (index, txid_byte) in [0x84u8, 0x85].into_iter().enumerate() {
            let unconfirmed_tx: i64 = conn
                .query_row(
                    "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                     VALUES (?1, 200, 90) RETURNING id_tx",
                    [vec![txid_byte; 32]],
                    |row| row.get(0),
                )
                .unwrap();
            conn.execute(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, ?2, ?3, ?4, X'51', ?5, ?6)",
                (
                    unconfirmed_tx,
                    index as i64,
                    account_row,
                    &address,
                    marginal_fee as i64,
                    address_id,
                ),
            )
            .unwrap();
        }
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.immature_income, 0);
        assert_eq!(balances.dust, 2000);
        assert_eq!(balances.incoming, 2 * marginal_fee);
        assert_eq!(balances.incoming_dust, 0);
    }

    /// Two unconfirmed legacy outputs that are each equal to the marginal fee are economic
    /// together, so neither is incoming dust.
    #[test]
    fn spending_balance_groups_unconfirmed_transparent_incoming_dust() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let (address_id, address): (i64, String) = conn
            .query_row(
                "SELECT id, address FROM addresses WHERE account_id = ?1 LIMIT 1",
                [account_row],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        for txid_byte in [0x86u8, 0x87] {
            let tx_id: i64 = conn
                .query_row(
                    "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                     VALUES (?1, 200, 90) RETURNING id_tx",
                    [vec![txid_byte; 32]],
                    |row| row.get(0),
                )
                .unwrap();
            conn.execute(
                "INSERT INTO transparent_received_outputs
                    (transaction_id, output_index, account_id, address, script, value_zat, address_id)
                 VALUES (?1, 0, ?2, ?3, X'51', ?4, ?5)",
                (
                    tx_id,
                    account_row,
                    &address,
                    marginal_fee as i64,
                    address_id,
                ),
            )
            .unwrap();
        }
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.incoming, 2 * marginal_fee);
        assert_eq!(balances.incoming_dust, 0);
        assert_eq!(balances.dust, 0);
    }

    /// An unmined shielded note at the marginal fee is incoming dust, not confirmed dust.
    #[test]
    fn spending_balance_keeps_unmined_shielded_dust_out_of_confirmed_dust() {
        use secrecy::SecretVec;
        use zcash_client_backend::data_api::{Account as _, AccountBirthday, WalletWrite};
        use zcash_primitives::block::BlockHash;

        use crate::interop::DbInit;

        let network = Network::TestNetwork;
        let wallet_dir = testdir::testdir!();
        let data_file = wallet_dir.join("wallet.sqlite");
        let mut db = Db::init(&data_file, network).unwrap();
        let seed = SecretVec::new(vec![0x5a; 64]);
        let birthday =
            AccountBirthday::from_viewing_parts(BlockHeight::from_u32(1), BlockHash([0; 32]), None);
        let (account, _) = db
            .data
            .import_account_hd("spend", &seed, zip32::AccountId::ZERO, &birthday, None)
            .unwrap();

        let conn = rusqlite::Connection::open(&db.path).unwrap();
        conn.execute("DELETE FROM scan_queue", []).unwrap();
        conn.execute(
            "INSERT INTO scan_queue (block_range_start, block_range_end, priority) VALUES (1, 100, 10)",
            [],
        )
        .unwrap();
        let marginal_fee: u64 = FeeRule::standard()
            .marginal_fee(&network, BlockHeight::from_u32(100))
            .into();
        let account_row: i64 = conn
            .query_row(
                "SELECT id FROM accounts WHERE uuid = ?1",
                [account.id().expose_uuid()],
                |row| row.get(0),
            )
            .unwrap();
        let tx_id: i64 = conn
            .query_row(
                "INSERT INTO transactions (txid, expiry_height, min_observed_height)
                 VALUES (?1, 200, 90) RETURNING id_tx",
                [vec![0x88; 32]],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO orchard_received_notes
                (transaction_id, action_index, account_id, diversifier, value,
                 rho, rseed, is_change, memo, recipient_key_scope)
             VALUES (?1, 0, ?2, zeroblob(11), ?3, zeroblob(32), zeroblob(32), 0, X'F6', 0)",
            (tx_id, account_row, marginal_fee as i64),
        )
        .unwrap();
        drop(conn);

        let balances = get_user_balances(
            &DbInit {
                data_file: data_file.into_os_string().into_string().unwrap(),
                network: network.into(),
            },
            &account.id(),
            ConfirmationsPolicy::default(),
        )
        .unwrap();
        assert_eq!(balances.incoming, marginal_fee);
        assert_eq!(balances.incoming_dust, marginal_fee);
        assert_eq!(balances.dust, 0);
    }
}
