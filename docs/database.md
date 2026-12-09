# Flappy database

Flappy uses PostgreSQL 18 and EF Core 10. The web process reads its connection string from `FLAPPY_POSTGRES`. One authoritative game process owns the active rooms and holds the Flappy advisory lease. Every image includes the web server and migration commands.

## Develop

Use the .NET 10 SDK, PostgreSQL 18, and a dedicated disposable database. Set `FLAPPY_POSTGRES` in your shell to that database. From the checkout root run:

```sh
dotnet tool restore
dotnet restore flappy.sln
dotnet run --project FlappyServer -- --migrate
dotnet run --project FlappyServer
```

Entities and mappings are in `FlappyServer/Persistence`. Change the model, add a named migration, and inspect its Up, Down and model snapshot. Preserve published migrations. For changes that remove data, document recovery or use an expand/backfill/contract sequence across compatible releases.

```sh
dotnet ef migrations add ChangeName --project FlappyServer --output-dir Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project FlappyServer
dotnet ef migrations script PreviousName ChangeName --project FlappyServer
dotnet ef migrations script ChangeName PreviousName --project FlappyServer
```

Use full migration IDs with the image's `--migrate-to` command. Run the .NET suite with `FLAPPY_TEST_POSTGRES_MIGRATION` pointing to a **fresh disposable database**. Run the live JavaScript predictor suite with `FLAPPY_TEST_POSTGRES` pointing to a second fresh database. Both suites create persistent fixtures. Set `FLAPPY_TEST_BUILD_CONFIGURATION=Release` for a Release build.

```sh
dotnet build flappy.sln -c Release
dotnet run --project FlappyTest -c Release --no-build
node --test FlappyTest/netcode.test.mjs
```

## Deploy an image

1. Pin the candidate and previous image digests. Use the same candidate digest for migration and serving. Check the host, database name, and role for both connections. Back up only the Flappy database with `pg_dump -Fc`, restrict access to the dump, and verify a restore into an isolated database. Dumps contain password and session hashes.
2. Drain active games and stop the old app so its counters flush and it releases the database lease. Run one candidate migration job with the database-owner connection. For example, load the migration connection into the operator shell and run `docker run --rm -e FLAPPY_POSTGRES "$IMAGE" --migrate`. Attach the same Docker network as the PostgreSQL service when using a service hostname.
3. On an empty database, the job creates Genesis and subsequent migrations. On an existing PostgreSQL installation, it checks the Flappy tables, columns, defaults, constraints and indexes before recording Genesis. Resolve a drift report against a restored copy. Repeating a completed migration is safe. After an interrupted job, rerun the same image and inspect migration history.
4. Provision a separate login for the server. Grant it CONNECT on the Flappy database, USAGE on its schema, SELECT on `"__EFMigrationsHistory"`, and SELECT/INSERT/UPDATE/DELETE on the game tables it uses. The old-image compatibility marker table is `flappy_store_state`. The deployment owner applies grants to new tables before starting the candidate. Keep both passwords in the deployment secret store.
5. Start the candidate with the runtime connection. Check `/ready` for connectivity and the expected migration history, `/api/version` for the image revision, and `/health` for game health. Check sign-in, a saved session, a guest preference, solo and multiplayer results, and a restart on the test installation before promoting a release. Inspect leaderboard values by mode, ranks, crew records and global/player counter totals.

## Rollback

For an application rollback, stop the candidate and restart the previous compatible image on the same database. The original PostgreSQL image requires its original owner connection for its startup DDL. Keep its container configuration with the previous digest. Verify an existing session and a new write before returning traffic.

For a schema downgrade, stop writers, take a fresh backup, and use the **newer** image with `--migrate-to 20261209191558_Genesis` or another supported full ID. Review the scripts in `FlappyServer/Persistence/Sql`. Downgrading to Genesis drops the new device identity and counter retry tables. Returning to the earlier image on the expanded schema preserves those tables. Genesis is the adoption floor. Recover a pre-Genesis installation by restoring the verified dump into a separate database and switching the connection after validation. Account for writes made since that dump before switching.

## One-time JSON import

Existing PostgreSQL installations adopt their rows in place. For a file-based installation, stop the old game, retain an immutable backup, and mount a separate copy at `/legacy`. Run the image with the migration login and `--import-json /legacy`. The importer requires empty migrated game tables and verifies counts and file hashes before committing. A retry with the same verified files recognizes the recorded import. Recognized names are `accounts.json`, `settings.json`, `chat.json`, `changelog.json`, `endurance.json`, `gameplay.json`, `ratings.json`, `leaderboard.json`, and `flaps.json`.

After testing, stop the game and run `--cleanup-import /legacy` against the writable working copy. It removes only recognized files matching receipts in that database. Remove the mount from the game container. Retain the separate recovery backup according to the host's backup policy.

## Scaling

Use a writable primary endpoint for the game and migration job. Database updates use transactions, best-score upserts, per-player ranked finalization locks, and additive counter batches with a per-writer retry sequence. The authoritative process keeps room state and service caches in memory and holds one PostgreSQL session lease. After loss of that session, restart the game against the writable primary. Adding database standbys is compatible with this arrangement. Multiple active game processes require distributed room ownership, matchmaking, notifications and cache coordination before lifting the lease. Keep authentication and immediate read-after-write operations on the primary.
