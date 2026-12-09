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
