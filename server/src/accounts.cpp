#include "accounts.hpp"
#include <json-c/json.h>
#include <algorithm>
#include <cerrno>
#include <cstring>
#include <fcntl.h>
#include <stdexcept>
#include <sys/stat.h>
#include <unistd.h>

namespace {
struct Statement {
    sqlite3_stmt* value = nullptr;
    Statement(sqlite3* db, const char* sql) {
        if (sqlite3_prepare_v2(db, sql, -1, &value, nullptr) != SQLITE_OK)
            throw std::runtime_error(std::string("database prepare: ") + sqlite3_errmsg(db));
    }
    ~Statement() { sqlite3_finalize(value); }
};
void exec(sqlite3* db, const char* sql) {
    char* error = nullptr;
    if (sqlite3_exec(db, sql, nullptr, nullptr, &error) != SQLITE_OK) {
        std::string message = error ? error : "database error";
        sqlite3_free(error); throw std::runtime_error(message);
    }
}
void read_key(const std::string& path, unsigned char* key) {
    int fd = open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NOFOLLOW);
    if (fd < 0 && errno == ENOENT) {
        unsigned char generated[crypto_secretbox_KEYBYTES];
        randombytes_buf(generated, sizeof(generated));
        fd = open(path.c_str(), O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC | O_NOFOLLOW, 0600);
        if (fd < 0) { sodium_memzero(generated, sizeof(generated)); throw std::runtime_error("cannot create database key"); }
        ssize_t n = write(fd, generated, sizeof(generated));
        bool ok = n == sizeof(generated) && fsync(fd) == 0;
        if (close(fd) != 0) ok = false;
        sodium_memzero(generated, sizeof(generated));
        if (!ok) { unlink(path.c_str()); throw std::runtime_error("cannot save database key"); }
        fd = open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NOFOLLOW);
    }
    if (fd < 0) throw std::runtime_error("cannot open database key");
    struct stat st{};
    if (fstat(fd, &st) != 0 || !S_ISREG(st.st_mode) || (st.st_mode & 0077) != 0 || st.st_size != crypto_secretbox_KEYBYTES) {
        close(fd); throw std::runtime_error("database key must be a regular 32-byte file with permissions 0600");
    }
    ssize_t n = read(fd, key, crypto_secretbox_KEYBYTES); close(fd);
    if (n != crypto_secretbox_KEYBYTES) throw std::runtime_error("cannot read database key");
}
std::string required_string(json_object* o, const char* key) {
    json_object* v = nullptr;
    if (!json_object_object_get_ex(o, key, &v) || !json_object_is_type(v, json_type_string)) throw std::runtime_error("invalid account data");
    return std::string(json_object_get_string(v), json_object_get_string_len(v));
}
std::int64_t required_int(json_object* o, const char* key) {
    json_object* v = nullptr;
    if (!json_object_object_get_ex(o, key, &v) || !json_object_is_type(v, json_type_int)) throw std::runtime_error("invalid account data");
    auto n = json_object_get_int64(v); if (n < 0) throw std::runtime_error("invalid account data"); return n;
}
}
Accounts::Accounts(const std::string& path, const std::string& key_path) {
    if (sodium_init() < 0) throw std::runtime_error("libsodium initialization failed");
    struct stat key_stat{}, database_stat{};
    if (stat(key_path.c_str(), &key_stat) != 0 && errno == ENOENT &&
        stat(path.c_str(), &database_stat) == 0 && database_stat.st_size > 0)
        throw std::runtime_error("database key is missing for existing database");
    unsigned char master[crypto_kdf_KEYBYTES]{};
    read_key(key_path, master);
    crypto_kdf_derive_from_key(key_, sizeof(key_), 1, "ACCTDB01", master);
    crypto_kdf_derive_from_key(index_key_, sizeof(index_key_), 1, "ACCTID01", master);
    sodium_memzero(master, sizeof(master));
    if (sqlite3_open(path.c_str(), &db_) != SQLITE_OK) { std::string message = sqlite3_errmsg(db_); sqlite3_close(db_); db_ = nullptr; throw std::runtime_error(message); }
    try { exec(db_, "CREATE TABLE IF NOT EXISTS accounts (id BLOB PRIMARY KEY, record BLOB NOT NULL)"); }
    catch (...) { sqlite3_close(db_); db_ = nullptr; throw; }
}
Accounts::~Accounts() { if (db_) sqlite3_close(db_); sodium_memzero(key_, sizeof(key_)); sodium_memzero(index_key_, sizeof(index_key_)); }
std::vector<unsigned char> Accounts::id(const std::string& name) const {
    std::vector<unsigned char> result(crypto_generichash_BYTES);
    crypto_generichash(result.data(), result.size(), reinterpret_cast<const unsigned char*>(name.data()), name.size(), index_key_, sizeof(index_key_));
    return result;
}
bool Accounts::load(const std::string& name, Account& account) {
    auto identifier = id(name); Statement statement(db_, "SELECT record FROM accounts WHERE id=?");
    sqlite3_bind_blob(statement.value, 1, identifier.data(), identifier.size(), SQLITE_TRANSIENT);
    int rc = sqlite3_step(statement.value);
    if (rc == SQLITE_DONE) return false;
    if (rc != SQLITE_ROW) throw std::runtime_error("database read failed");
    int length = sqlite3_column_bytes(statement.value, 0);
    const auto* blob = static_cast<const unsigned char*>(sqlite3_column_blob(statement.value, 0));
    if (length < static_cast<int>(crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES)) throw std::runtime_error("invalid encrypted account");
    std::vector<unsigned char> plain(length - crypto_secretbox_NONCEBYTES - crypto_secretbox_MACBYTES);
    if (crypto_secretbox_open_easy(plain.data(), blob + crypto_secretbox_NONCEBYTES, length - crypto_secretbox_NONCEBYTES, blob, key_) != 0) throw std::runtime_error("account decryption failed: wrong key or corrupted database");
    json_tokener* tok = json_tokener_new();
    if (!tok) throw std::runtime_error("JSON parser allocation failed");
    std::string json(plain.begin(), plain.end()); sodium_memzero(plain.data(), plain.size());
    json_tokener_set_flags(tok, JSON_TOKENER_STRICT);
    json_object* object = json_tokener_parse_ex(tok, json.c_str(), static_cast<int>(json.size()) + 1);
    bool valid = json_tokener_get_error(tok) == json_tokener_success && object && json_object_is_type(object, json_type_object);
    json_tokener_free(tok); sodium_memzero(json.data(), json.size());
    if (!valid) { if (object) json_object_put(object); throw std::runtime_error("invalid account data"); }
    try {
        account.name = required_string(object, "name"); account.password_hash = required_string(object, "password_hash");
        account.wins = required_int(object, "wins"); account.matches = required_int(object, "matches");
        json_object* value = nullptr;
        if (!json_object_object_get_ex(object, "beat_bot", &value) || !json_object_is_type(value, json_type_boolean)) throw std::runtime_error("invalid account data");
        account.beat_bot = json_object_get_boolean(value);
        if (account.name != name) throw std::runtime_error("invalid account identity");
        json_object_put(object);
    } catch (...) { json_object_put(object); throw; }
    return true;
}
void Accounts::save(const Account& account) {
    auto identifier = id(account.name);
    json_object* o = json_object_new_object();
    json_object_object_add(o, "name", json_object_new_string(account.name.c_str()));
    json_object_object_add(o, "password_hash", json_object_new_string(account.password_hash.c_str()));
    json_object_object_add(o, "wins", json_object_new_int64(account.wins));
    json_object_object_add(o, "matches", json_object_new_int64(account.matches));
    json_object_object_add(o, "beat_bot", json_object_new_boolean(account.beat_bot));
    std::string plain = json_object_to_json_string_ext(o, JSON_C_TO_STRING_PLAIN); json_object_put(o);
    std::vector<unsigned char> blob(crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES + plain.size());
    randombytes_buf(blob.data(), crypto_secretbox_NONCEBYTES);
    crypto_secretbox_easy(blob.data() + crypto_secretbox_NONCEBYTES, reinterpret_cast<const unsigned char*>(plain.data()), plain.size(), blob.data(), key_);
    sodium_memzero(plain.data(), plain.size());
    Statement statement(db_, "INSERT OR REPLACE INTO accounts(id,record) VALUES(?,?)");
    sqlite3_bind_blob(statement.value, 1, identifier.data(), identifier.size(), SQLITE_TRANSIENT);
    sqlite3_bind_blob(statement.value, 2, blob.data(), blob.size(), SQLITE_TRANSIENT);
    if (sqlite3_step(statement.value) != SQLITE_DONE) throw std::runtime_error("database write failed");
}
bool Accounts::create(const std::string& name, const std::string& password) {
    Account account;
    if (load(name, account)) return false;
    char hash[crypto_pwhash_STRBYTES];
    if (crypto_pwhash_str(hash, password.data(), password.size(), crypto_pwhash_OPSLIMIT_INTERACTIVE, crypto_pwhash_MEMLIMIT_INTERACTIVE) != 0) throw std::runtime_error("password hashing failed");
    std::string password_hash(hash); sodium_memzero(hash, sizeof(hash));
    return create_hashed(name, password_hash);
}
bool Accounts::find(const std::string& name, Account& account) { return load(name, account); }
bool Accounts::create_hashed(const std::string& name, const std::string& password_hash) {
    Account account;
    if (load(name, account)) return false;
    account.name = name; account.password_hash = password_hash; save(account); return true;
}
bool Accounts::authenticate(const std::string& name, const std::string& password) {
    Account account;
    return load(name, account) && crypto_pwhash_str_verify(account.password_hash.c_str(), password.data(), password.size()) == 0;
}
Account Accounts::get(const std::string& name) { Account account; if (!load(name, account)) throw std::runtime_error("account not found"); return account; }
std::vector<Account> Accounts::leaderboard() {
    // Decrypt records directly; IDs are deliberately not reversible to names.
    std::vector<Account> result;
    Statement query(db_, "SELECT id, record FROM accounts");
    while (true) {
        int rc = sqlite3_step(query.value); if (rc == SQLITE_DONE) break;
        if (rc != SQLITE_ROW) throw std::runtime_error("database read failed");
        int id_length = sqlite3_column_bytes(query.value, 0);
        const auto* stored_id = static_cast<const unsigned char*>(sqlite3_column_blob(query.value, 0));
        int size = sqlite3_column_bytes(query.value, 1);
        const auto* data = static_cast<const unsigned char*>(sqlite3_column_blob(query.value, 1));
        if (size < static_cast<int>(crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES)) throw std::runtime_error("invalid encrypted account");
        std::vector<unsigned char> plain(size - crypto_secretbox_NONCEBYTES - crypto_secretbox_MACBYTES);
        if (crypto_secretbox_open_easy(plain.data(), data + crypto_secretbox_NONCEBYTES, size - crypto_secretbox_NONCEBYTES, data, key_) != 0) throw std::runtime_error("account decryption failed");
        std::string text(plain.begin(), plain.end()); sodium_memzero(plain.data(), plain.size());
        json_object* obj = json_tokener_parse(text.c_str()); sodium_memzero(text.data(), text.size());
        if (!obj || !json_object_is_type(obj, json_type_object)) { if (obj) json_object_put(obj); throw std::runtime_error("invalid account data"); }
        try {
            Account entry; entry.name = required_string(obj, "name"); entry.wins = required_int(obj, "wins");
            auto expected_id = id(entry.name);
            if (id_length != static_cast<int>(expected_id.size()) || !stored_id ||
                sodium_memcmp(stored_id, expected_id.data(), expected_id.size()) != 0)
                throw std::runtime_error("invalid account identity");
            if (entry.wins) result.push_back(entry);
            json_object_put(obj);
        } catch (...) { json_object_put(obj); throw; }
    }
    std::sort(result.begin(), result.end(), [](const Account& a, const Account& b){ return a.wins != b.wins ? a.wins > b.wins : a.name < b.name; });
    if (result.size() > 10) result.resize(10);
    return result;
}
void Accounts::finish(const std::string& first, const std::string& second, int winner, bool bot) {
    exec(db_, "BEGIN IMMEDIATE");
    try {
        for (int i = 0; i < (bot ? 1 : 2); ++i) {
            Account account = get(i == 0 ? first : second);
            if (account.matches == INT64_MAX || (winner == i && account.wins == INT64_MAX)) throw std::runtime_error("account statistics limit reached");
            ++account.matches;
            if (winner == i) { ++account.wins; if (bot) account.beat_bot = true; }
            save(account);
        }
        exec(db_, "COMMIT");
    } catch (...) { sqlite3_exec(db_, "ROLLBACK", nullptr, nullptr, nullptr); throw; }
}
