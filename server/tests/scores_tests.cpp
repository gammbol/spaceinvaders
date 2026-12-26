#include "scores.hpp"
#include <cassert>
#include <cstdlib>
#include <fstream>
#include <stdexcept>
#include <string>
#include <unistd.h>
int main() {
    char path[] = "/tmp/space-scores-XXXXXX";
    int fd = mkstemp(path); assert(fd >= 0); close(fd); unlink(path);
    {
        Scores s(path); assert(s.all().empty());
        assert(s.record_win("Alice")); assert(s.record_win("Alice")); assert(s.record_win("Bob"));
    }
    {
        Scores s(path); assert(s.all().at("Alice") == 2 && s.all().at("Bob") == 1);
    }
    { std::ofstream out(path); out << "invalid json"; }
    bool failed = false;
    try { Scores s(path); } catch (const std::runtime_error&) { failed = true; }
    assert(failed); unlink(path);
    Scores no_dir(std::string(path) + "/missing");
    assert(!no_dir.record_win("Alice") && no_dir.all().empty());
}
