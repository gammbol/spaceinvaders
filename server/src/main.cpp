#include "server.hpp"
#include "log.hpp"
#include <csignal>
#include <cstdlib>
#include <iostream>
#include <string>

namespace { volatile std::sig_atomic_t stop = 0; void handle_signal(int) { stop = 1; } }
int main(int argc, char** argv) {
    if (argc > 3) { std::cerr << "Usage: space-server [port] [scores-file]\n"; return 2; }
    unsigned long port = 7777;
    try {
        if (argc >= 2) { std::string text = argv[1]; std::size_t n = 0; port = std::stoul(text, &n); if (n != text.size() || port == 0 || port > 65535) throw std::invalid_argument("port"); }
        std::signal(SIGINT, handle_signal); std::signal(SIGTERM, handle_signal); std::signal(SIGPIPE, SIG_IGN);
        Server server(static_cast<unsigned short>(port), argc == 3 ? argv[2] : "scores.json");
        std::cout << "Listening on 0.0.0.0:" << port << std::endl;
        log_event("INFO", "server_started port=", port, " scores_file=", argc == 3 ? argv[2] : "scores.json");
        server.run(stop);
        log_event("INFO", "server_stopped");
    } catch (const std::exception& e) { log_event("ERROR", "server_error message=", e.what()); return 1; }
}
