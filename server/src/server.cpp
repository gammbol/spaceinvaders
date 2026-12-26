#include "server.hpp"
#include "log.hpp"
#include <algorithm>
#include <arpa/inet.h>
#include <cerrno>
#include <chrono>
#include <cstring>
#include <fcntl.h>
#include <iostream>
#include <netinet/in.h>
#include <poll.h>
#include <stdexcept>
#include <sys/socket.h>
#include <unistd.h>

namespace {
using Clock = std::chrono::steady_clock;
constexpr size_t max_line = 4096, max_output = 262144, max_clients = 256;
json_object* object(const char* type) { auto* o = json_object_new_object(); json_object_object_add(o, "type", json_object_new_string(type)); return o; }
void integer(json_object* o, const char* k, int v) { json_object_object_add(o, k, json_object_new_int(v)); }
void number(json_object* o, const char* k, double v) { json_object_object_add(o, k, json_object_new_double(v)); }
void string(json_object* o, const char* k, const std::string& v) { json_object_object_add(o, k, json_object_new_string_len(v.data(), static_cast<int>(v.size()))); }
bool get_string(json_object* o, const char* k, std::string& result) {
    json_object* v = nullptr;
    if (!json_object_object_get_ex(o, k, &v) || !json_object_is_type(v, json_type_string)) return false;
    result.assign(json_object_get_string(v), json_object_get_string_len(v)); return true;
}
bool get_int(json_object* o, const char* k, int& result) {
    json_object* v = nullptr;
    if (!json_object_object_get_ex(o, k, &v) || !json_object_is_type(v, json_type_int)) return false;
    auto n = json_object_get_int64(v); if (n < -2147483647LL-1 || n > 2147483647LL) return false;
    result = static_cast<int>(n); return true;
}
bool get_bool(json_object* o, const char* k, bool& result) {
    json_object* v = nullptr;
    if (!json_object_object_get_ex(o, k, &v) || !json_object_is_type(v, json_type_boolean)) return false;
    result = json_object_get_boolean(v); return true;
}
void nonblock(int fd) { int flags = fcntl(fd, F_GETFL); if (flags == -1 || fcntl(fd, F_SETFL, flags | O_NONBLOCK) == -1) throw std::runtime_error("fcntl failed"); }
json_object* world(const game::Match& m) {
    auto* out = object("state");
    json_object_object_add(out, "tick", json_object_new_int64(static_cast<int64_t>(m.tick)));
    auto* players = json_object_new_array();
    for (const auto& p : m.players) { auto* v = json_object_new_object(); number(v,"x",p.x); number(v,"y",p.y); integer(v,"lives",p.lives); json_object_array_add(players,v); }
    json_object_object_add(out,"players",players);
    auto* shots = json_object_new_array();
    for (const auto& s : m.projectiles) { auto* v = json_object_new_object(); number(v,"x",s.x); number(v,"y",s.y); integer(v,"owner",s.owner); json_object_array_add(shots,v); }
    json_object_object_add(out,"projectiles",shots);
    auto* barriers = json_object_new_array();
    for (const auto& b : m.barriers) if (b.hp > 0) { auto* v = json_object_new_object(); number(v,"x",b.x); number(v,"y",b.y); integer(v,"hp",b.hp); json_object_array_add(barriers,v); }
    json_object_object_add(out,"barriers",barriers);
    return out;
}
}
Server::Server(unsigned short port, const std::string& path) : scores_(path) {
    listener_ = socket(AF_INET, SOCK_STREAM, 0);
    if (listener_ == -1) throw std::runtime_error("socket failed");
    try {
        int yes = 1;
        if (setsockopt(listener_, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes)) == -1) throw std::runtime_error("setsockopt failed");
        nonblock(listener_);
        sockaddr_in addr{}; addr.sin_family = AF_INET; addr.sin_addr.s_addr = htonl(INADDR_ANY); addr.sin_port = htons(port);
        if (bind(listener_, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == -1 || listen(listener_, 128) == -1) throw std::runtime_error(std::string("bind/listen: ") + std::strerror(errno));
    } catch (...) { close(listener_); listener_ = -1; throw; }
}
Server::~Server() { for (auto& [fd, c] : clients_) close(fd); if (listener_ != -1) close(listener_); }
void Server::send(Client& c, json_object* obj) {
    std::string data = json_object_to_json_string_ext(obj, JSON_C_TO_STRING_PLAIN); data += '\n'; json_object_put(obj);
    if (c.output.size() + data.size() > max_output) { close_client(c,"output_limit"); return; }
    c.output += data;
}
void Server::close_client(Client& c, const std::string& reason) {
    if (!c.closing) { c.closing = true; c.close_reason = reason; }
}
void Server::error(Client& c, const char* code, const char* message) {
    log_event("WARN", "request_rejected fd=", c.fd, " peer=", c.peer, " name=", c.name.empty() ? "-" : c.name, " room=", c.room, " code=", code, " message=", message);
    auto* o = object("error"); string(o,"code",code); string(o,"message",message); send(c,o);
}
void Server::accept_clients() {
    for (;;) {
        sockaddr_in address{}; socklen_t address_size = sizeof(address);
        int fd = accept(listener_, reinterpret_cast<sockaddr*>(&address), &address_size);
        if (fd < 0) { if (errno == EINTR) continue; if (errno != EAGAIN && errno != EWOULDBLOCK) log_event("ERROR", "accept_failed message=", std::strerror(errno)); return; }
        char address_text[INET_ADDRSTRLEN]{};
        const char* ip = inet_ntop(AF_INET, &address.sin_addr, address_text, sizeof(address_text));
        std::string peer = std::string(ip ? ip : "unknown") + ":" + std::to_string(ntohs(address.sin_port));
        if (clients_.size() >= max_clients) { log_event("WARN", "connection_rejected peer=", peer, " reason=client_limit"); close(fd); continue; }
        try { nonblock(fd); } catch (const std::exception& e) { log_event("ERROR", "connection_rejected peer=", peer, " reason=", e.what()); close(fd); continue; }
        clients_.emplace(fd, Client{fd, peer, {}, {}, {}, {}, 0, false});
        log_event("INFO", "connected fd=", fd, " peer=", peer);
        auto* msg = object("hello"); integer(msg,"version",1); send(clients_.at(fd),msg);
    }
}
void Server::receive(Client& c) {
    char buf[4096];
    // Bound the work per poll iteration so one connection cannot starve the simulation.
    for (int reads = 0; reads < 16; ++reads) {
        ssize_t n = recv(c.fd, buf, sizeof(buf), 0);
        if (n == 0) { close_client(c,"peer_closed"); return; }
        if (n < 0) { if (errno == EINTR) continue; if (errno != EAGAIN && errno != EWOULDBLOCK) close_client(c,std::string("recv: ") + std::strerror(errno)); return; }
        c.input.append(buf, static_cast<size_t>(n));
        for (;;) {
            auto end = c.input.find('\n');
            if (end == std::string::npos) break;
            if (end > max_line) { close_client(c,"input_limit"); return; }
            std::string line = c.input.substr(0,end); c.input.erase(0,end+1);
            auto* tok = json_tokener_new();
            json_tokener_set_flags(tok, JSON_TOKENER_STRICT);
            auto* obj = json_tokener_parse_ex(tok, line.c_str(), static_cast<int>(line.size()) + 1);
            bool valid = line.find('\0') == std::string::npos && json_tokener_get_error(tok) == json_tokener_success && obj && json_object_is_type(obj,json_type_object);
            json_tokener_free(tok);
            if (valid) command(c,obj); else error(c,"invalid_json","Expected a JSON object");
            if (obj) json_object_put(obj);
            if (c.closing) return;
        }
        if (c.input.size() > max_line) { close_client(c,"input_limit"); return; }
    }
}
void Server::command(Client& c, json_object* o) {
    std::string type;
    if (!get_string(o,"type",type)) { error(c,"invalid_request","Missing type"); return; }
    if (type == "login") {
        std::string name;
        if (!c.name.empty()) { error(c,"invalid_state","Already logged in"); return; }
        if (!get_string(o,"name",name) || name.empty() || name.size() > 24 || !std::all_of(name.begin(),name.end(),[](unsigned char ch){ return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_'; })) { error(c,"invalid_name","Use 1-24 ASCII letters, digits or underscore"); return; }
        for (const auto& [fd, other] : clients_) if (other.name == name) { error(c,"name_in_use","Name already connected"); return; }
        c.name = name; log_event("INFO", "login fd=", c.fd, " peer=", c.peer, " name=", c.name); auto* msg = object("logged_in"); string(msg,"name",name); send(c,msg); return;
    }
    if (c.name.empty()) { error(c,"not_logged_in","Login first"); return; }
    if (type == "list_rooms") {
        log_event("INFO", "list_rooms name=", c.name, " fd=", c.fd);
        auto* msg = object("rooms"); auto* list = json_object_new_array();
        for (auto& [id, r] : rooms_) if (r.second == -1) { auto* item = json_object_new_object(); integer(item,"id",id); string(item,"host",clients_.at(r.first).name); json_object_array_add(list,item); }
        json_object_object_add(msg,"rooms",list); send(c,msg); return;
    }
    if (type == "scores") {
        log_event("INFO", "scores_requested name=", c.name, " fd=", c.fd);
        auto* msg = object("scores"); auto* list = json_object_new_array();
        std::vector<std::pair<std::string,unsigned long long>> ranking(scores_.all().begin(),scores_.all().end());
        std::sort(ranking.begin(),ranking.end(),[](const auto& a, const auto& b) { return a.second != b.second ? a.second > b.second : a.first < b.first; });
        if (ranking.size() > 10) ranking.resize(10);
        for (const auto& [name, wins] : ranking) { auto* item = json_object_new_object(); string(item,"name",name); json_object_object_add(item,"wins",json_object_new_int64(static_cast<int64_t>(wins))); json_object_array_add(list,item); }
        json_object_object_add(msg,"scores",list); send(c,msg); return;
    }
    if (type == "create_room") {
        if (c.room) { error(c,"invalid_state","Leave your room first"); return; }
        if (next_room_ == 2147483647) { error(c,"unavailable","Room IDs exhausted"); return; }
        int id = next_room_++; rooms_.emplace(id, Room{id,c.fd,-1,{}}); c.room = id;
        log_event("INFO", "room_created room=", id, " host=", c.name);
        auto* msg = object("room_created"); integer(msg,"room_id",id); send(c,msg); return;
    }
    if (type == "join_room") {
        int id;
        if (c.room) { error(c,"invalid_state","Leave your room first"); return; }
        if (!get_int(o,"room_id",id)) { error(c,"invalid_request","room_id must be an integer"); return; }
        auto it = rooms_.find(id);
        if (it == rooms_.end() || it->second.second != -1) { error(c,"room_unavailable","Room does not exist or is full"); return; }
        auto& room = it->second; room.second = c.fd; c.room = id;
        log_event("INFO", "match_started room=", id, " player0=", clients_.at(room.first).name, " player1=", c.name);
        for (int i = 0; i < 2; ++i) { auto* msg = object("match_start"); integer(msg,"room_id",id); integer(msg,"you",i); auto* names = json_object_new_array(); json_object_array_add(names,json_object_new_string(clients_.at(room.first).name.c_str())); json_object_array_add(names,json_object_new_string(c.name.c_str())); json_object_object_add(msg,"names",names); send(clients_.at(i == 0 ? room.first : room.second),msg); }
        for (int fd : {room.first, room.second}) send(clients_.at(fd),world(room.match));
        return;
    }
    if (type == "leave_room") { if (!c.room) { error(c,"invalid_state","Not in a room"); return; } leave(c,false); send(c,object("left_room")); return; }
    if (type == "input") {
        int move; bool fire;
        auto it = rooms_.find(c.room);
        if (it == rooms_.end() || it->second.second == -1) { error(c,"invalid_state","Not in a match"); return; }
        if (!get_int(o,"move",move) || move < -1 || move > 1 || !get_bool(o,"fire",fire)) { error(c,"invalid_request","move must be -1, 0 or 1; fire must be boolean"); return; }
        it->second.match.players[it->second.first == c.fd ? 0 : 1].input = {move,fire}; return;
    }
    error(c,"unknown_type","Unknown message type");
}
void Server::finish(int id, int winner, const char* reason) {
    auto it = rooms_.find(id); if (it == rooms_.end()) return;
    const Room& room = it->second;
    bool saved = true;
    if (winner >= 0) { auto winfd = winner == 0 ? room.first : room.second; saved = scores_.record_win(clients_.at(winfd).name); if (!saved) log_event("ERROR", "score_save_failed room=", id, " winner=", clients_.at(winfd).name); }
    log_event("INFO", "match_finished room=", id, " player0=", clients_.at(room.first).name, " player1=", clients_.at(room.second).name, " winner=", winner < 0 ? "draw" : clients_.at(winner == 0 ? room.first : room.second).name, " reason=", reason, " score_saved=", saved ? "true" : "false");
    for (int fd : {room.first, room.second}) {
        auto ci = clients_.find(fd); if (ci == clients_.end()) continue;
        ci->second.room = 0;
        if (!ci->second.closing) { auto* msg = object("match_end"); integer(msg,"winner",winner); string(msg,"reason",reason); json_object_object_add(msg,"score_saved",json_object_new_boolean(saved)); send(ci->second,msg); }
    }
    rooms_.erase(it);
}
void Server::leave(Client& c, bool disconnected) {
    auto it = rooms_.find(c.room); if (it == rooms_.end()) { c.room = 0; return; }
    log_event("INFO", "room_left room=", c.room, " name=", c.name, " reason=", disconnected ? "disconnect" : "leave");
    if (it->second.second == -1) { rooms_.erase(it); c.room = 0; return; }
    int opponent = it->second.first == c.fd ? it->second.second : it->second.first;
    int winner = clients_.at(opponent).closing ? -1 : (it->second.first == c.fd ? 1 : 0);
    finish(c.room, winner, disconnected ? "disconnect" : "forfeit");
}
void Server::update() {
    std::vector<int> finished;
    for (auto& [id, room] : rooms_) if (room.second != -1) {
        room.match.step();
        for (int fd : {room.first, room.second}) { auto& c = clients_.at(fd); if (!c.closing) send(c,world(room.match)); }
        if (room.match.winner != -2) finished.push_back(id);
    }
    for (int id : finished) finish(id,rooms_.at(id).match.winner,"destroyed");
}
void Server::cleanup() {
    for (auto it = clients_.begin(); it != clients_.end();) {
        if (!it->second.closing) { ++it; continue; }
        log_event("INFO", "disconnected fd=", it->second.fd, " peer=", it->second.peer, " name=", it->second.name.empty() ? "-" : it->second.name, " room=", it->second.room, " reason=", it->second.close_reason);
        leave(it->second,true); close(it->first); it = clients_.erase(it);
    }
}
void Server::run(const volatile std::sig_atomic_t& stop) {
    auto next = Clock::now() + std::chrono::milliseconds(50);
    while (!stop) {
        std::vector<pollfd> fds{{listener_,POLLIN,0}};
        for (auto& [fd,c] : clients_) fds.push_back({fd,static_cast<short>(POLLIN | (c.output.empty() ? 0 : POLLOUT)),0});
        auto delay = std::chrono::duration_cast<std::chrono::milliseconds>(next - Clock::now()).count();
        int rc = poll(fds.data(),fds.size(),static_cast<int>(std::clamp<long long>(delay,0,50)));
        if (rc < 0 && errno != EINTR) throw std::runtime_error(std::string("poll: ") + std::strerror(errno));
        if (rc > 0 && (fds[0].revents & POLLIN)) accept_clients();
        for (size_t i = 1; i < fds.size(); ++i) {
            auto it = clients_.find(fds[i].fd); if (it == clients_.end()) continue;
            auto& c = it->second; short events = fds[i].revents;
            if (events & (POLLERR | POLLNVAL)) close_client(c,"poll_error");
            if (!c.closing && (events & POLLIN)) receive(c);
            if (!c.closing && (events & POLLOUT) && !c.output.empty()) {
                ssize_t n = ::send(c.fd,c.output.data(),c.output.size(),0);
                if (n > 0) c.output.erase(0,static_cast<size_t>(n));
                else if (n < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR) close_client(c,std::string("send: ") + std::strerror(errno));
            }
            if (events & POLLHUP) close_client(c,"peer_hangup");
        }
        cleanup();
        auto now = Clock::now();
        if (now >= next) { update(); cleanup(); next += std::chrono::milliseconds(50); if (next <= now) next = now + std::chrono::milliseconds(50); }
    }
}
