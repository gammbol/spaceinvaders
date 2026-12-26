#pragma once
#include "game.hpp"
#include "scores.hpp"
#include <csignal>
#include <map>
#include <string>
#include <vector>
#include <json-c/json.h>

class Server {
public:
    Server(unsigned short port, const std::string& scores_path);
    ~Server();
    void run(const volatile std::sig_atomic_t& stop);
private:
    struct Client { int fd; std::string peer, name, input, output, close_reason; int room = 0; bool closing = false; };
    struct Room { int id; int first; int second = -1; game::Match match; };
    int listener_ = -1;
    int next_room_ = 1;
    std::map<int, Client> clients_;
    std::map<int, Room> rooms_;
    Scores scores_;
    void accept_clients();
    void receive(Client& c);
    void command(Client& c, json_object* obj);
    void send(Client& c, json_object* obj);
    void close_client(Client& c, const std::string& reason);
    void error(Client& c, const char* code, const char* message);
    void leave(Client& c, bool disconnected);
    void finish(int room_id, int winner, const char* reason);
    void update();
    void cleanup();
};
