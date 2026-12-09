START TRANSACTION;
CREATE TABLE flappy_guest_devices (
    "TokenHash" text NOT NULL,
    "DisplayName" character varying(16) NOT NULL,
    CONSTRAINT "PK_flappy_guest_devices" PRIMARY KEY ("TokenHash")
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261209192013_GuestDevices', '10.0.16');

COMMIT;

START TRANSACTION;
CREATE TABLE flappy_counter_writers (
    "Id" uuid NOT NULL,
    "Sequence" bigint NOT NULL,
    CONSTRAINT "PK_flappy_counter_writers" PRIMARY KEY ("Id")
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261209192731_CounterWriters', '10.0.16');

COMMIT;

START TRANSACTION;
ALTER TABLE flappy_store_state ADD "LastChangelogId" bigint;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261209203116_ChangelogIdHistory', '10.0.16');

COMMIT;

START TRANSACTION;
ALTER TABLE flappy_accounts ADD "CoinPipes" bigint NOT NULL DEFAULT 0;
ALTER TABLE flappy_accounts ADD "Coins" bigint NOT NULL DEFAULT 0;
ALTER TABLE flappy_accounts ADD "EquippedCosmetics" integer NOT NULL DEFAULT 0;
ALTER TABLE flappy_accounts ADD "OwnedCosmetics" text[] NOT NULL DEFAULT (ARRAY[]::text[]);
ALTER TABLE flappy_accounts ADD "Theme" text NOT NULL DEFAULT 'classic';

CREATE TABLE flappy_coin_awards (
    "Id" uuid NOT NULL,
    CONSTRAINT "PK_flappy_coin_awards" PRIMARY KEY ("Id")
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261209213113_CustomizationCoins', '10.0.16');

COMMIT;
