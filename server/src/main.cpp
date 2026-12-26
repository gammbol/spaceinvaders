#include "server.hpp"
#include "log.hpp"
#include <csignal>
#include <iostream>
#include <string>

namespace { volatile std::sig_atomic_t stop = 0; void handle_signal(int) { stop = 1; } }
int main(int argc, char** argv) {
    if (argc != 6) {
        std::cerr << "Usage: space-server <port> <accounts.db> <database.key> <tls-cert.pem> <tls-key.pem>\n";
        return 2;
    }
    try {
        std::string text = argv[1]; std::size_t n = 0;
        unsigned long port = std::stoul(text, &n);
        if (n != text.size() || port == 0 || port > 65535) throw std::invalid_argument("invalid port");
        std::signal(SIGINT, handle_signal); std::signal(SIGTERM, handle_signal); std::signal(SIGPIPE, SIG_IGN);
        Server server(static_cast<unsigned short>(port), argv[2], argv[3], argv[4], argv[5]);
        std::cout << "Listening on 0.0.0.0:" << port << std::endl;
        log_event("INFO", "server_started port=", port);
        server.run(stop);
        log_event("INFO", "server_stopped");
    } catch (const std::exception& e) { log_event("ERROR", "server_error message=", e.what()); return 1; }
}
