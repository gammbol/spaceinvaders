#include "server.hpp"
#include "bot.hpp"
#include "log.hpp"
#include <algorithm>
#include <arpa/inet.h>
#include <cerrno>
#include <chrono>
#include <cstring>
#include <fcntl.h>
#include <limits>
#include <poll.h>
#include <stdexcept>
#include <sys/socket.h>
#include <unistd.h>

namespace {
constexpr size_t max_line = 4096, max_output = 262144, max_clients = 256, max_spectators = 32;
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
bool valid_name(const std::string& name) {
    return !name.empty() && name.size() <= 24 && std::all_of(name.begin(), name.end(), [](unsigned char ch){ return (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_'; });
}
bool valid_utf8(const std::string& text) {
    for (size_t i = 0; i < text.size();) {
        unsigned char first = static_cast<unsigned char>(text[i++]);
        if (first < 0x80) continue;
        unsigned value, remaining, minimum;
        if (first >= 0xc2 && first <= 0xdf) { value = first & 0x1f; remaining = 1; minimum = 0x80; }
        else if (first >= 0xe0 && first <= 0xef) { value = first & 0x0f; remaining = 2; minimum = 0x800; }
        else if (first >= 0xf0 && first <= 0xf4) { value = first & 0x07; remaining = 3; minimum = 0x10000; }
        else return false;
        if (i + remaining > text.size()) return false;
        while (remaining--) {
            auto next = static_cast<unsigned char>(text[i++]);
            if ((next & 0xc0) != 0x80) return false;
            value = (value << 6) | (next & 0x3f);
        }
        if (value < minimum || value > 0x10ffff || (value >= 0xd800 && value <= 0xdfff)) return false;
    }
    return true;
}
json_object* world(const game::Match& m, int room) {
    auto* out = object("state"); integer(out, "room_id", room);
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
json_object* achievement_list(const Account& account) {
    auto* list = json_object_new_array();
    if (account.wins >= 1) json_object_array_add(list, json_object_new_string("first_win"));
    if (account.wins >= 5) json_object_array_add(list, json_object_new_string("five_wins"));
    if (account.beat_bot) json_object_array_add(list, json_object_new_string("beat_bot"));
    if (account.matches >= 10) json_object_array_add(list, json_object_new_string("ten_matches"));
    return list;
}
}
Server::Server(unsigned short port, const std::string& database, const std::string& database_key,
               const std::string& certificate, const std::string& tls_key)
    : port_(port), accounts_(database, database_key) {
    // Fail on a wrong key before accepting players.
    accounts_.leaderboard();
    tls_context_ = SSL_CTX_new(TLS_server_method());
    if (!tls_context_) throw std::runtime_error("TLS context failed");
    try {
        if (SSL_CTX_set_min_proto_version(tls_context_, TLS1_2_VERSION) != 1 ||
            SSL_CTX_use_certificate_chain_file(tls_context_, certificate.c_str()) != 1 ||
            SSL_CTX_use_PrivateKey_file(tls_context_, tls_key.c_str(), SSL_FILETYPE_PEM) != 1 ||
            SSL_CTX_check_private_key(tls_context_) != 1) throw std::runtime_error("invalid TLS certificate or private key");
        listener_ = socket(AF_INET, SOCK_STREAM, 0); udp_fd_ = socket(AF_INET, SOCK_DGRAM, 0);
        if (listener_ == -1 || udp_fd_ == -1) throw std::runtime_error("socket failed");
        int yes = 1;
        if (setsockopt(listener_, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes)) == -1) throw std::runtime_error("setsockopt failed");
        nonblock(listener_); nonblock(udp_fd_);
        sockaddr_in addr{}; addr.sin_family = AF_INET; addr.sin_addr.s_addr = htonl(INADDR_ANY); addr.sin_port = htons(port);
        if (bind(listener_, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == -1 || listen(listener_, 128) == -1 ||
            bind(udp_fd_, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == -1) throw std::runtime_error(std::string("bind/listen: ") + std::strerror(errno));
    } catch (...) {
        if (listener_ != -1) close(listener_);
        if (udp_fd_ != -1) close(udp_fd_);
        SSL_CTX_free(tls_context_); tls_context_ = nullptr; throw;
    }
}
Server::~Server() {
    for (auto& [fd, c] : clients_) { SSL_free(c.tls); close(fd); sodium_memzero(c.udp_key.data(), c.udp_key.size()); }
    if (listener_ != -1) close(listener_);
    if (udp_fd_ != -1) close(udp_fd_);
    SSL_CTX_free(tls_context_);
}
void Server::send(Client& c, json_object* obj) {
    std::string data = json_object_to_json_string_ext(obj, JSON_C_TO_STRING_PLAIN); data += '\n'; json_object_put(obj);
    if (c.output.size() + data.size() > max_output) { close_client(c,"output_limit"); return; }
    c.output += data;
}
void Server::send_state(Client& c, const game::Match& match) {
    auto* msg = world(match, c.room);
    if (c.udp_bound) {
        auto packet = udp::seal(c.udp_id, c.udp_key, json_object_to_json_string_ext(msg, JSON_C_TO_STRING_PLAIN));
        if (!packet.empty()) {
            ::sendto(udp_fd_, packet.data(), packet.size(), 0, reinterpret_cast<sockaddr*>(&c.udp_address), sizeof(c.udp_address));
            json_object_put(msg); return;
        }
    }
    send(c, msg);
}
void Server::send_achievements(Client& c) {
    auto account = accounts_.get(c.name);
    auto* msg = object("achievements"); json_object_object_add(msg,"unlocked",achievement_list(account)); send(c,msg);
}
void Server::close_client(Client& c, const std::string& reason) { if (!c.closing) { c.closing = true; c.close_reason = reason; } }
void Server::error(Client& c, const char* code, const char* message) {
    log_event("WARN", "request_rejected fd=", c.fd, " name=", c.name.empty() ? "-" : c.name, " room=", c.room, " code=", code);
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
        try { nonblock(fd); } catch (...) { close(fd); continue; }
        SSL* tls = SSL_new(tls_context_);
        if (!tls || SSL_set_fd(tls, fd) != 1) { SSL_free(tls); close(fd); continue; }
        SSL_set_accept_state(tls);
        SSL_set_mode(tls, SSL_MODE_ENABLE_PARTIAL_WRITE | SSL_MODE_ACCEPT_MOVING_WRITE_BUFFER);
        Client client; client.fd = fd; client.connection = next_connection_++; client.address = address.sin_addr.s_addr; client.peer = peer; client.tls = tls; client.handshake_want = POLLIN;
        clients_.emplace(fd, std::move(client));
        log_event("INFO", "connected fd=", fd, " peer=", peer);
    }
}
void Server::handshake(Client& c) {
    int rc = SSL_accept(c.tls);
    if (rc == 1) { c.handshake = true; c.handshake_want = 0; auto* msg = object("hello"); integer(msg,"version",2); send(c,msg); return; }
    int error_code = SSL_get_error(c.tls, rc);
    if (error_code == SSL_ERROR_WANT_READ) c.handshake_want = POLLIN;
    else if (error_code == SSL_ERROR_WANT_WRITE) c.handshake_want = POLLOUT;
    else close_client(c,"tls_handshake_failed");
}
void Server::receive(Client& c) {
    char buf[4096];
    for (int reads = 0; reads < 16; ++reads) {
        int n = SSL_read(c.tls, buf, sizeof(buf));
        if (n <= 0) {
            int code = SSL_get_error(c.tls,n);
            c.read_wants_write = code == SSL_ERROR_WANT_WRITE;
            if (code != SSL_ERROR_WANT_READ && code != SSL_ERROR_WANT_WRITE) close_client(c,"tls_read_closed");
            return;
        }
        c.read_wants_write = false;
        c.input.append(buf, static_cast<size_t>(n));
        for (;;) {
            auto end = c.input.find('\n'); if (end == std::string::npos) break;
            if (end > max_line) { close_client(c,"input_limit"); return; }
            std::string line = c.input.substr(0,end); c.input.erase(0,end+1);
            auto* tok = json_tokener_new();
            if (!tok) { close_client(c,"memory_error"); return; }
            json_tokener_set_flags(tok, JSON_TOKENER_STRICT);
            auto* obj = json_tokener_parse_ex(tok, line.c_str(), static_cast<int>(line.size()) + 1);
            bool valid = line.find('\0') == std::string::npos && json_tokener_get_error(tok) == json_tokener_success && obj && json_object_is_type(obj,json_type_object);
            json_tokener_free(tok);
            try { if (valid) command(c,obj); else error(c,"invalid_json","Expected a JSON object"); }
            catch (const std::exception& e) { log_event("ERROR", "request_failed fd=", c.fd, " message=", e.what()); error(c,"server_error","Operation failed"); }
            if (obj) json_object_put(obj);
            sodium_memzero(line.data(),line.size());
            if (c.closing) return;
        }
        if (c.input.size() > max_line) { close_client(c,"input_limit"); return; }
    }
}
void Server::flush(Client& c) {
    if (!c.write_size) c.write_size = c.output.size();
    if (!c.write_size) return;
    int n = SSL_write(c.tls, c.output.data(), static_cast<int>(c.write_size));
    if (n > 0) { c.output.erase(0,static_cast<size_t>(n)); c.write_size = 0; c.write_want = 0; return; }
    int code = SSL_get_error(c.tls,n);
    if (code == SSL_ERROR_WANT_READ) c.write_want = POLLIN;
    else if (code == SSL_ERROR_WANT_WRITE) c.write_want = POLLOUT;
    else close_client(c,"tls_write_closed");
}
void Server::receive_udp() {
    for (int i = 0; i < 32; ++i) {
        unsigned char packet[udp::max_datagram + 1]; sockaddr_in from{}; socklen_t length = sizeof(from);
        ssize_t n = recvfrom(udp_fd_,packet,sizeof(packet),0,reinterpret_cast<sockaddr*>(&from),&length);
        if (n < 0) { if (errno == EINTR) continue; return; }
        if (static_cast<size_t>(n) > udp::max_datagram || n < static_cast<ssize_t>(udp::id_size)) continue;
        for (auto& [fd,c] : clients_) {
            if (!c.udp_offered || c.udp_bound || sodium_memcmp(packet,c.udp_id.data(),udp::id_size) != 0) continue;
            sockaddr_in tcp{}; socklen_t tcp_len = sizeof(tcp);
            if (getpeername(fd,reinterpret_cast<sockaddr*>(&tcp),&tcp_len) != 0 || tcp.sin_addr.s_addr != from.sin_addr.s_addr) break;
            std::string message;
            if (udp::open(packet,n,c.udp_id,c.udp_key,message) && message == "bind") {
                c.udp_bound = true; c.udp_address = from;
                auto* msg = object("udp_ready"); string(msg,"id",udp::hex(c.udp_id.data(),c.udp_id.size())); send(c,msg);
            }
            break;
        }
    }
}
void Server::command(Client& c, json_object* o) {
    std::string type;
    if (!get_string(o,"type",type)) { error(c,"invalid_request","Missing type"); return; }
    if (c.auth_pending) { error(c,"invalid_state","Authentication in progress"); return; }
    if (type == "register" || type == "login") {
        std::string name, password;
        if (!c.name.empty()) { error(c,"invalid_state","Already logged in"); return; }
        if (!get_string(o,"name",name) || !valid_name(name) || !get_string(o,"password",password) ||
            password.size() < 8 || password.size() > 128 || password.find('\0') != std::string::npos) {
            error(c,"invalid_credentials","Name must be 1-24 ASCII letters, digits or underscore; password must be 8-128 bytes"); return;
        }
        auto now = Clock::now();
        for (auto it = auth_rates_.begin(); it != auth_rates_.end();) {
            if (now - it->second.start >= std::chrono::minutes(1)) it = auth_rates_.erase(it); else ++it;
        }
        auto rate = auth_rates_.find(c.address);
        if (rate == auth_rates_.end()) {
            if (auth_rates_.size() >= 4096) { sodium_memzero(password.data(),password.size()); error(c,"unavailable","Authentication rate limit capacity reached"); return; }
            rate = auth_rates_.emplace(c.address, Rate{now,0}).first;
        }
        if (rate->second.attempts >= 20) { sodium_memzero(password.data(),password.size()); error(c,"rate_limited","Too many authentication attempts; retry later"); return; }
        ++rate->second.attempts;
        Account account; bool exists = accounts_.find(name,account);
        if (type == "register" && exists) { sodium_memzero(password.data(),password.size()); error(c,"name_in_use","Account already exists"); return; }
        AuthJob job{c.fd,c.connection,type == "register",exists,name,std::move(password),account.password_hash};
        if (!auth_.submit(std::move(job))) { error(c,"unavailable","Authentication queue is full"); return; }
        c.auth_pending = true; return;
    }
    if (c.name.empty()) { error(c,"not_logged_in","Login first"); return; }
    if (type == "list_rooms") {
        auto* msg = object("rooms"); auto* list = json_object_new_array();
        for (auto& [id, r] : rooms_) if (!r.active()) { auto* item = json_object_new_object(); integer(item,"id",id); string(item,"host",clients_.at(r.first).name); json_object_array_add(list,item); }
        json_object_object_add(msg,"rooms",list); send(c,msg); return;
    }
    if (type == "list_matches") {
        auto* msg = object("matches"); auto* list = json_object_new_array();
        for (auto& [id, r] : rooms_) if (r.active()) {
            auto* item = json_object_new_object(); integer(item,"id",id);
            auto* names = json_object_new_array(); json_object_array_add(names,json_object_new_string(clients_.at(r.first).name.c_str()));
            json_object_array_add(names,json_object_new_string(r.bot ? "Bot" : clients_.at(r.second).name.c_str()));
            json_object_object_add(item,"names",names); json_object_object_add(item,"bot",json_object_new_boolean(r.bot));
            integer(item,"spectators",static_cast<int>(r.spectators.size())); json_object_array_add(list,item);
        }
        json_object_object_add(msg,"matches",list); send(c,msg); return;
    }
    if (type == "scores") {
        auto* msg = object("scores"); auto* list = json_object_new_array();
        for (const auto& account : accounts_.leaderboard()) { auto* item = json_object_new_object(); string(item,"name",account.name); json_object_object_add(item,"wins",json_object_new_int64(account.wins)); json_object_array_add(list,item); }
        json_object_object_add(msg,"scores",list); send(c,msg); return;
    }
    if (type == "get_achievements") { send_achievements(c); return; }
    if (type == "create_room" || type == "play_bot") {
        if (c.room) { error(c,"invalid_state","Leave your room first"); return; }
        if (next_room_ == 2147483647) { error(c,"unavailable","Room IDs exhausted"); return; }
        int id = next_room_++; Room room; room.id = id; room.first = c.fd; room.bot = type == "play_bot";
        auto it = rooms_.emplace(id,std::move(room)).first; c.room = id;
        log_event("INFO", "room_created room=", id, " host=", c.name, " bot=", it->second.bot);
        if (it->second.bot) start(it->second);
        else { auto* msg = object("room_created"); integer(msg,"room_id",id); send(c,msg); }
        return;
    }
    if (type == "join_room" || type == "spectate") {
        int id;
        if (c.room) { error(c,"invalid_state","Leave your room first"); return; }
        if (!get_int(o,"room_id",id)) { error(c,"invalid_request","room_id must be an integer"); return; }
        auto it = rooms_.find(id);
        if (it == rooms_.end()) { error(c,"room_unavailable","Room does not exist"); return; }
        auto& room = it->second;
        if (type == "join_room") {
            if (room.active()) { error(c,"room_unavailable","Room is full"); return; }
            room.second = c.fd; c.room = id; start(room); return;
        }
        if (!room.active() || room.spectators.size() >= max_spectators) { error(c,"room_unavailable","Match unavailable"); return; }
        room.spectators.push_back(c.fd); c.room = id; c.spectator = true;
        auto* msg = object("spectate_start"); integer(msg,"room_id",id); json_object_object_add(msg,"bot",json_object_new_boolean(room.bot));
        auto* names = json_object_new_array(); json_object_array_add(names,json_object_new_string(clients_.at(room.first).name.c_str()));
        json_object_array_add(names,json_object_new_string(room.bot ? "Bot" : clients_.at(room.second).name.c_str())); json_object_object_add(msg,"names",names);
        send(c,msg); send_state(c,room.match); log_event("INFO", "spectate room=",id," name=",c.name); return;
    }
    if (type == "leave_room") { if (!c.room) { error(c,"invalid_state","Not in a room"); return; } leave(c,false); send(c,object("left_room")); return; }
    if (type == "chat") {
        std::string text; auto it = rooms_.find(c.room);
        if (it == rooms_.end()) { error(c,"invalid_state","Not in a room"); return; }
        if (!get_string(o,"message",text) || text.empty() || text.size() > 500 || text.find('\0') != std::string::npos || !valid_utf8(text)) { error(c,"invalid_request","Message must contain 1-500 UTF-8 bytes"); return; }
        auto now = Clock::now();
        if (now - c.chat_window >= std::chrono::seconds(10)) { c.chat_window = now; c.chat_count = 0; }
        if (c.chat_count >= 5) { error(c,"rate_limited","Too many chat messages"); return; }
        ++c.chat_count;
        auto emit = [&](int fd) { auto* msg = object("chat"); integer(msg,"room_id",c.room); string(msg,"from",c.name); string(msg,"message",text); send(clients_.at(fd),msg); };
        emit(it->second.first); if (!it->second.bot && it->second.second != -1) emit(it->second.second);
        for (int fd : it->second.spectators) emit(fd);
        return;
    }
    if (type == "input") {
        int move; bool fire; auto it = rooms_.find(c.room);
        if (it == rooms_.end() || !it->second.active() || c.spectator) { error(c,"invalid_state","Not in a match as a player"); return; }
        if (!get_int(o,"move",move) || move < -1 || move > 1 || !get_bool(o,"fire",fire)) { error(c,"invalid_request","move must be -1, 0 or 1; fire must be boolean"); return; }
        it->second.match.players[it->second.first == c.fd ? 0 : 1].input = {move,fire}; return;
    }
    if (type == "udp_offer") {
        randombytes_buf(c.udp_id.data(),c.udp_id.size()); randombytes_buf(c.udp_key.data(),c.udp_key.size());
        c.udp_offered = true; c.udp_bound = false;
        auto* msg = object("udp_offer"); string(msg,"id",udp::hex(c.udp_id.data(),c.udp_id.size()));
        string(msg,"key",udp::hex(c.udp_key.data(),c.udp_key.size())); integer(msg,"port",port_); send(c,msg); return;
    }
    if (type == "udp_disable") { c.udp_offered = c.udp_bound = false; sodium_memzero(c.udp_key.data(),c.udp_key.size()); send(c,object("udp_disabled")); return; }
    error(c,"unknown_type","Unknown message type");
}
void Server::complete_auth() {
    for (auto& result : auth_.take()) {
        auto it = clients_.find(result.fd);
        if (it == clients_.end() || it->second.connection != result.connection || it->second.closing) continue;
        auto& c = it->second; c.auth_pending = false;
        try {
            if (result.failed) { error(c,"server_error","Authentication failed"); continue; }
            if (result.registration) {
                if (!accounts_.create_hashed(result.name,result.hash)) { error(c,"name_in_use","Account already exists"); continue; }
                auto* msg = object("registered"); string(msg,"name",result.name); send(c,msg);
                log_event("INFO", "account_registered name=",result.name); continue;
            }
            if (!result.valid) { ++c.failures; error(c,"invalid_credentials","Incorrect name or password"); if (c.failures >= 5) close_client(c,"authentication_limit"); continue; }
            bool taken = false;
            for (const auto& [fd, other] : clients_) if (other.name == result.name) { taken = true; break; }
            if (taken) { error(c,"name_in_use","Account already connected"); continue; }
            c.name = result.name; c.failures = 0;
            auto* msg = object("logged_in"); string(msg,"name",c.name); send(c,msg);
            log_event("INFO", "login fd=",c.fd," name=",c.name);
        } catch (const std::exception& e) { log_event("ERROR", "authentication_failed message=",e.what()); error(c,"server_error","Operation failed"); }
    }
}
void Server::start(Room& room) {
    log_event("INFO", "match_started room=", room.id, " player0=", clients_.at(room.first).name, " player1=", room.bot ? "Bot" : clients_.at(room.second).name);
    auto names = [&] {
        auto* a = json_object_new_array(); json_object_array_add(a,json_object_new_string(clients_.at(room.first).name.c_str()));
        json_object_array_add(a,json_object_new_string(room.bot ? "Bot" : clients_.at(room.second).name.c_str())); return a;
    };
    for (int i = 0; i < (room.bot ? 1 : 2); ++i) {
        auto& client = clients_.at(i == 0 ? room.first : room.second);
        auto* msg = object("match_start"); integer(msg,"room_id",room.id); integer(msg,"you",i); json_object_object_add(msg,"names",names());
        json_object_object_add(msg,"bot",json_object_new_boolean(room.bot)); send(client,msg); send_state(client,room.match);
    }
}
void Server::finish(int id, int winner, const char* reason) {
    auto it = rooms_.find(id); if (it == rooms_.end()) return;
    const Room& room = it->second;
    const std::string first = clients_.at(room.first).name;
    const std::string second = room.bot ? "Bot" : clients_.at(room.second).name;
    bool saved = true;
    try { accounts_.finish(first, room.bot ? "" : second, winner, room.bot); }
    catch (const std::exception& e) { saved = false; log_event("ERROR", "score_save_failed room=", id, " message=", e.what()); }
    log_event("INFO", "match_finished room=", id, " player0=",first," player1=",second," winner=",winner," reason=",reason," score_saved=",saved);
    std::vector<int> recipients{room.first}; if (!room.bot) recipients.push_back(room.second);
    recipients.insert(recipients.end(),room.spectators.begin(),room.spectators.end());
    for (int fd : recipients) {
        auto ci = clients_.find(fd); if (ci == clients_.end()) continue;
        ci->second.room = 0; bool spectator = ci->second.spectator; ci->second.spectator = false;
        if (!ci->second.closing) {
            auto* msg = object("match_end"); integer(msg,"room_id",id); integer(msg,"winner",winner); string(msg,"reason",reason); json_object_object_add(msg,"score_saved",json_object_new_boolean(saved)); send(ci->second,msg);
            if (saved && !spectator) { try { send_achievements(ci->second); } catch (const std::exception& e) { log_event("ERROR", "achievements_failed message=", e.what()); } }
        }
    }
    rooms_.erase(it);
}
void Server::leave(Client& c, bool disconnected) {
    auto it = rooms_.find(c.room); if (it == rooms_.end()) { c.room = 0; c.spectator = false; return; }
    if (c.spectator) {
        auto& list = it->second.spectators; list.erase(std::remove(list.begin(),list.end(),c.fd),list.end());
        c.room = 0; c.spectator = false; return;
    }
    if (!it->second.active()) { rooms_.erase(it); c.room = 0; return; }
    if (it->second.bot) { finish(c.room,1,disconnected ? "disconnect" : "forfeit"); return; }
    int opponent = it->second.first == c.fd ? it->second.second : it->second.first;
    int winner = clients_.at(opponent).closing ? -1 : (it->second.first == c.fd ? 1 : 0);
    finish(c.room,winner,disconnected ? "disconnect" : "forfeit");
}
void Server::update() {
    std::vector<int> finished;
    for (auto& [id, room] : rooms_) if (room.active()) {
        if (room.bot) room.match.players[1].input = game::bot_input(room.match,1);
        room.match.step();
        auto emit = [&](int fd) { auto& c = clients_.at(fd); if (!c.closing) send_state(c,room.match); };
        emit(room.first); if (!room.bot) emit(room.second); for (int fd : room.spectators) emit(fd);
        if (room.match.winner != -2) finished.push_back(id);
    }
    for (int id : finished) finish(id,rooms_.at(id).match.winner,"destroyed");
}
void Server::cleanup() {
    for (auto it = clients_.begin(); it != clients_.end();) {
        if (!it->second.closing) { ++it; continue; }
        log_event("INFO", "disconnected fd=",it->first," name=",it->second.name.empty() ? "-" : it->second.name," reason=",it->second.close_reason);
        leave(it->second,true); SSL_free(it->second.tls); sodium_memzero(it->second.udp_key.data(),it->second.udp_key.size()); close(it->first); it = clients_.erase(it);
    }
}
void Server::run(const volatile std::sig_atomic_t& stop) {
    auto next = Clock::now() + std::chrono::milliseconds(50);
    while (!stop) {
        std::vector<pollfd> fds{{listener_,POLLIN,0},{udp_fd_,POLLIN,0}};
        bool buffered = false;
        for (auto& [fd,c] : clients_) {
            short events = 0;
            if (!c.handshake) events = c.handshake_want;
            else if (c.write_want) events = c.write_want;
            else if (c.read_wants_write) events = POLLOUT;
            else { events = POLLIN | (c.output.empty() ? 0 : POLLOUT); if (SSL_pending(c.tls) > 0) buffered = true; }
            fds.push_back({fd,events,0});
        }
        auto delay = std::chrono::duration_cast<std::chrono::milliseconds>(next - Clock::now()).count();
        int rc = poll(fds.data(),fds.size(),buffered ? 0 : static_cast<int>(std::clamp<long long>(delay,0,50)));
        if (rc < 0 && errno != EINTR) throw std::runtime_error(std::string("poll: ") + std::strerror(errno));
        if (fds[0].revents & POLLIN) accept_clients();
        if (fds[1].revents & POLLIN) receive_udp();
        for (size_t i = 2; i < fds.size(); ++i) {
            auto it = clients_.find(fds[i].fd); if (it == clients_.end()) continue;
            auto& c = it->second; short events = fds[i].revents;
            if (events & (POLLERR | POLLNVAL)) close_client(c,"poll_error");
            if (!c.closing && !c.handshake && (events & c.handshake_want)) handshake(c);
            else if (!c.closing && c.handshake) {
                if (c.write_want) { if (events & c.write_want) flush(c); }
                else if (c.read_wants_write) { if (events & POLLOUT) receive(c); }
                else {
                    if ((events & POLLIN) || SSL_pending(c.tls) > 0) receive(c);
                    if (!c.closing && !c.read_wants_write && (events & POLLOUT) && !c.output.empty()) flush(c);
                }
            }
            if (events & POLLHUP) close_client(c,"peer_hangup");
        }
        auto now = Clock::now();
        for (auto& [fd,c] : clients_) if ((!c.handshake || c.name.empty()) && now - c.connected > std::chrono::seconds(30)) close_client(c,"login_timeout");
        complete_auth();
        cleanup();
        if (now >= next) { update(); cleanup(); next += std::chrono::milliseconds(50); if (next <= now) next = now + std::chrono::milliseconds(50); }
    }
}
