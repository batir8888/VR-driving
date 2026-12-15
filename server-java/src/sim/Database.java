package sim;

import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.*;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** Одно обращение к серверу работает с одним согласованным снимком SQLite. */
final class Database {
    private final Connection connection;
    private String exportId;

    private Database(Connection connection) {
        this.connection = connection;
    }

    interface Work<T> {
        T run(Database db) throws SQLException;
    }

    static <T> T transaction(Path data, Path store, Work<T> work) {
        try {
            Files.createDirectories(store);
            String url = "jdbc:sqlite:" + store.resolve("practice.sqlite").toAbsolutePath();
            try (Connection c = DriverManager.getConnection(url); Statement s = c.createStatement()) {
                s.execute("PRAGMA foreign_keys=ON");
                s.execute("PRAGMA busy_timeout=5000");
                c.setAutoCommit(false);
                Database db = new Database(c);
                T value;
                try {
                    long version = (long) db.one("PRAGMA user_version").get("user_version");
                    if (version == 0) {
                        try (InputStream input = Database.class.getResourceAsStream("/schema.sql")) {
                            if (input == null) throw new IOException("В сборке отсутствует schema.sql");
                            String ddl = new String(input.readAllBytes(), StandardCharsets.UTF_8);
                            for (String sql : ddl.split(";")) if (!sql.isBlank()) s.execute(sql);
                        }
                        JsonArchive.importExisting(db, data, store);
                    } else if (version != 1) {
                        throw new SQLException("Неизвестная версия базы данных " + version);
                    }
                    value = work.run(db);
                    c.commit();
                } catch (SQLException | RuntimeException | IOException ex) {
                    c.rollback();
                    throw ex;
                }
                // Экспорт можно повторить. Он не участвует в принятии решения о полноте журнала.
                if (db.exportId != null) {
                    try {
                        JsonArchive.export(db, store, db.exportId);
                    } catch (RuntimeException | SQLException ex) {
                        System.err.println("Не удалось обновить копию JSON для " + db.exportId + ": " + ex.getMessage());
                    }
                }
                return value;
            }
        } catch (IOException | SQLException e) {
            throw new IllegalStateException("Сбой хранилища попыток", e);
        }
    }

    void exportAfterCommit(String id) { exportId = id; }

    int execute(String sql, Object... args) throws SQLException {
        try (PreparedStatement p = connection.prepareStatement(sql)) {
            bind(p, args);
            return p.executeUpdate();
        }
    }

    void batch(String sql, List<Object[]> rows) throws SQLException {
        try (PreparedStatement p = connection.prepareStatement(sql)) {
            for (Object[] row : rows) {
                bind(p, row);
                p.addBatch();
            }
            if (!rows.isEmpty()) p.executeBatch();
        }
    }

    private static void bind(PreparedStatement p, Object[] args) throws SQLException {
        for (int i = 0; i < args.length; i++) p.setObject(i + 1, args[i]);
    }

    Map<String, Object> one(String sql, Object... args) throws SQLException {
        var rows = rows(sql, args);
        return rows.isEmpty() ? null : rows.get(0);
    }

    List<Map<String, Object>> rows(String sql, Object... args) throws SQLException {
        List<Map<String, Object>> rows = new ArrayList<>();
        try (PreparedStatement p = connection.prepareStatement(sql)) {
            bind(p, args);
            try (ResultSet rs = p.executeQuery()) {
                ResultSetMetaData fields = rs.getMetaData();
                while (rs.next()) {
                    Map<String, Object> row = new LinkedHashMap<>();
                    for (int i = 1; i <= fields.getColumnCount(); i++) {
                        Object v = rs.getObject(i);
                        if (v instanceof Integer n) v = n.longValue();
                        row.put(fields.getColumnLabel(i), v);
                    }
                    rows.add(row);
                }
            }
        }
        return rows;
    }
}
