START TRANSACTION;
DROP TABLE flappy_reward_settings;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261211155320_StoreRewards';

COMMIT;

START TRANSACTION;
ALTER TABLE flappy_npc_settings DROP COLUMN "MaxExtraPipes";

ALTER TABLE flappy_npc_settings DROP COLUMN "MinExtraPipes";

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261211015411_NpcFinishRange';

COMMIT;

START TRANSACTION;
ALTER TABLE flappy_npc_settings DROP COLUMN "Names";

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261210233419_NpcNamePool';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_npc_settings;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261210230652_QuickPlayNpcSettings';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_store_order;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261210052729_StoreOrder';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_store_prices;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261210033243_StorePrices';

COMMIT;

START TRANSACTION;
DROP INDEX flappy_settings_player_lower;

DROP TABLE flappy_admin_audit;

DROP INDEX "IX_flappy_guest_devices_LastActiveUtc";

ALTER TABLE flappy_guest_devices DROP COLUMN "LastActiveUtc";

ALTER TABLE flappy_accounts DROP COLUMN "CrewIdentity";

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261210030248_GuestExpiryCrewIdentityAndAudit';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_coin_awards;

ALTER TABLE flappy_accounts DROP COLUMN "CoinPipes";

ALTER TABLE flappy_accounts DROP COLUMN "Coins";

ALTER TABLE flappy_accounts DROP COLUMN "EquippedCosmetics";

ALTER TABLE flappy_accounts DROP COLUMN "OwnedCosmetics";

ALTER TABLE flappy_accounts DROP COLUMN "Theme";

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261209213113_CustomizationCoins';

COMMIT;

START TRANSACTION;
ALTER TABLE flappy_store_state DROP COLUMN "LastChangelogId";

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261209203116_ChangelogIdHistory';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_counter_writers;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261209192731_CounterWriters';

COMMIT;

START TRANSACTION;
DROP TABLE flappy_guest_devices;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261209192013_GuestDevices';

COMMIT;
