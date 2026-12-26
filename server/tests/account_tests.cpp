#include "accounts.hpp"
#include <cassert>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <unistd.h>
int main() {
    char dir[] = "/tmp/space-accounts-XXXXXX";
    assert(mkdtemp(dir));
    std::string db = std::string(dir) + "/accounts.db", key = std::string(dir) + "/accounts.key";
    {
        Accounts accounts(db, key);
        assert(accounts.create("Alice", "password123"));
        assert(!accounts.create("Alice", "different"));
        assert(accounts.create("Bob", "password456"));
        assert(accounts.authenticate("Alice", "password123"));
        assert(!accounts.authenticate("Alice", "wrong-password"));
        accounts.finish("Alice", "Bob", 0, false);
        accounts.finish("Alice", "", 0, true);
        assert(accounts.get("Alice").wins == 2 && accounts.get("Alice").beat_bot);
        assert(accounts.get("Bob").matches == 1);
        assert(accounts.leaderboard().at(0).name == "Alice");
        bool rolled_back = false;
        try { accounts.finish("Alice", "Missing", 0, false); }
        catch (const std::runtime_error&) { rolled_back = true; }
        assert(rolled_back && accounts.get("Alice").wins == 2 && accounts.get("Alice").matches == 2);
    }
    {
        std::ifstream input(db, std::ios::binary);
        std::string data((std::istreambuf_iterator<char>(input)), {});
        assert(data.find("Alice") == std::string::npos && data.find("password123") == std::string::npos);
    }
    { Accounts accounts(db, key); assert(accounts.authenticate("Alice", "password123") && accounts.get("Alice").wins == 2); }
    std::string wrong_key = std::string(dir) + "/wrong.key";
    std::filesystem::copy_file(key, wrong_key);
    {
        std::fstream output(wrong_key, std::ios::binary | std::ios::in | std::ios::out);
        char byte = 0; output.read(&byte, 1); byte ^= 1; output.seekp(0); output.write(&byte, 1);
    }
    bool wrong_rejected = false;
    try { Accounts accounts(db, wrong_key); accounts.leaderboard(); }
    catch (const std::runtime_error&) { wrong_rejected = true; }
    assert(wrong_rejected);
    sqlite3* raw = nullptr;
    assert(sqlite3_open(db.c_str(), &raw) == SQLITE_OK);
    assert(sqlite3_exec(raw, "UPDATE accounts SET id=randomblob(32) WHERE id=(SELECT id FROM accounts LIMIT 1)", nullptr, nullptr, nullptr) == SQLITE_OK);
    sqlite3_close(raw);
    bool tampering_rejected = false;
    try { Accounts accounts(db, key); accounts.leaderboard(); }
    catch (const std::runtime_error&) { tampering_rejected = true; }
    assert(tampering_rejected);
    std::filesystem::remove(key);
    bool refused = false;
    try { Accounts accounts(db, key); } catch (const std::runtime_error&) { refused = true; }
    assert(refused && !std::filesystem::exists(key));
    std::filesystem::remove_all(dir);
    std::cout << "account tests passed\n";
}
