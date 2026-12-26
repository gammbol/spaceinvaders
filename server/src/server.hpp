#pragma once
#include "accounts.hpp"
#include "auth_worker.hpp"
#include "game.hpp"
#include "udp.hpp"
#include <chrono>
#include <csignal>
#include <map>
#include <netinet/in.h>
#include <openssl/ssl.h>
#include <string>
#include <vector>
#include <json-c/json.h>

class Server {
public:
    Server(unsigned short port, const std::string& database, const std::string& database_key,
           const std::string& certificate, const std::string& tls_key);
    ~Server();
    void run(const volatile std::sig_atomic_t& stop);
private:
    using Clock = std::chrono::steady_clock;
    struct Client {
        int fd = -1;
        std::uint64_t connection = 0;
        std::uint32_t address = 0;
        SSL* tls = nullptr;
        std::string peer, name, input, output, close_reason;
        Clock::time_point connected = Clock::now(), chat_window = Clock::now();
        unsigned chat_count = 0;
        int room = 0, failures = 0;
        bool closing = false, handshake = false, spectator = false, read_wants_write = false, auth_pending = false;
        short handshake_want = 1, write_want = 0;
        size_t write_size = 0;
        udp::Id udp_id{}; udp::Key udp_key{};
        bool udp_offered = false, udp_bound = false;
        sockaddr_in udp_address{};
    };
    struct Room {
        int id = 0, first = -1, second = -1;
        bool bot = false;
        std::vector<int> spectators;
        game::Match match;
        bool active() const { return bot || second != -1; }
    };
    int listener_ = -1, udp_fd_ = -1;
    unsigned short port_;
    int next_room_ = 1;
    std::uint64_t next_connection_ = 1;
    SSL_CTX* tls_context_ = nullptr;
    struct Rate { Clock::time_point start; unsigned attempts = 0; };
    std::map<std::uint32_t, Rate> auth_rates_;
    std::map<int, Client> clients_;
    std::map<int, Room> rooms_;
    Accounts accounts_;
    AuthWorker auth_;
    void accept_clients();
    void receive(Client& c);
    void flush(Client& c);
    void receive_udp();
    void complete_auth();
    void handshake(Client& c);
    void command(Client& c, json_object* obj);
    void send(Client& c, json_object* obj);
    void send_state(Client& c, const game::Match& match);
    void send_achievements(Client& c);
    void close_client(Client& c, const std::string& reason);
    void error(Client& c, const char* code, const char* message);
    void leave(Client& c, bool disconnected);
    void finish(int room_id, int winner, const char* reason);
    void start(Room& room);
    void update();
    void cleanup();
};
