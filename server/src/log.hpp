#pragma once
#include <chrono>
#include <ctime>
#include <iostream>
#include <sstream>

// The event loop is single-threaded, so complete log records cannot interleave.
template <typename... Args>
void log_event(const char* level, Args&&... args) {
    const auto now = std::chrono::system_clock::now();
    const std::time_t timestamp = std::chrono::system_clock::to_time_t(now);
    std::tm utc{};
    gmtime_r(&timestamp, &utc);
    char time_buffer[21];
    std::strftime(time_buffer, sizeof(time_buffer), "%Y-%m-%dT%H:%M:%SZ", &utc);
    std::ostringstream line;
    line << time_buffer << " " << level << " ";
    (line << ... << args);
    std::cerr << line.str() << '\n';
}
