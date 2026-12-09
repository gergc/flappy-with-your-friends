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
