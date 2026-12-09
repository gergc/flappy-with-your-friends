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
