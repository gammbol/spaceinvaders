#pragma once
#include <cstdint>
#include <string>
#include <vector>
#include <sqlite3.h>
#include <sodium.h>

struct Account {
    std::string name;
    std::string password_hash;
    std::int64_t wins = 0;
    std::int64_t matches = 0;
    bool beat_bot = false;
};

// SQLite contains keyed identifiers and authenticated-encrypted account records.
class Accounts {
public:
    Accounts(const std::string& path, const std::string& key_path);
    ~Accounts();
    Accounts(const Accounts&) = delete;
    Accounts& operator=(const Accounts&) = delete;
    bool create(const std::string& name, const std::string& password);
    bool create_hashed(const std::string& name, const std::string& password_hash);
    bool find(const std::string& name, Account& account);
    bool authenticate(const std::string& name, const std::string& password);
    Account get(const std::string& name);
    std::vector<Account> leaderboard();
    void finish(const std::string& first, const std::string& second,
                int winner, bool bot);
private:
    sqlite3* db_ = nullptr;
    unsigned char key_[crypto_secretbox_KEYBYTES]{};
    unsigned char index_key_[crypto_generichash_KEYBYTES]{};
    std::vector<unsigned char> id(const std::string& name) const;
    bool load(const std::string& name, Account& account);
    void save(const Account& account);
};
