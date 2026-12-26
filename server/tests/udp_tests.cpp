#include "udp.hpp"
#include <cassert>
int main() {
    assert(sodium_init() >= 0);
    udp::Id id{}; udp::Key key{};
    randombytes_buf(id.data(), id.size()); randombytes_buf(key.data(), key.size());
    auto packet = udp::seal(id, key, "{\"type\":\"bind\"}");
    std::string result;
    assert(udp::open(packet.data(), packet.size(), id, key, result) && result == "{\"type\":\"bind\"}");
    packet.back() ^= 1;
    assert(!udp::open(packet.data(), packet.size(), id, key, result));
    assert(udp::seal(id, key, std::string(1200, 'x')).empty());
}
