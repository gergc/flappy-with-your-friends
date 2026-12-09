WITH relations AS (
    SELECT oid, relname FROM pg_class
    WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r','p')
      AND starts_with(relname, 'flappy_')
), signatures AS (
    SELECT concat_ws('|', r.relname, 'column', a.attname, format_type(a.atttypid,a.atttypmod),
        a.attnotnull, coalesce(pg_get_expr(d.adbin,d.adrelid),''), a.attidentity, a.attgenerated) AS signature
    FROM relations r JOIN pg_attribute a ON a.attrelid=r.oid
    LEFT JOIN pg_attrdef d ON d.adrelid=r.oid AND d.adnum=a.attnum
    WHERE a.attnum>0 AND NOT a.attisdropped
    UNION ALL
    SELECT concat_ws('|', r.relname,'constraint',c.conname,pg_get_constraintdef(c.oid),c.convalidated)
    FROM relations r JOIN pg_constraint c ON c.conrelid=r.oid WHERE c.contype IN ('p','u','c','f','x')
    UNION ALL
    SELECT concat_ws('|',r.relname,'index',pg_get_indexdef(i.indexrelid),i.indisvalid)
    FROM relations r JOIN pg_index i ON i.indrelid=r.oid
)
SELECT signature FROM signatures ORDER BY signature COLLATE "C"
