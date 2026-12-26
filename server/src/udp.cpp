#include "udp.hpp"
#include <algorithm>

namespace udp {
std::vector<unsigned char> seal(const Id& id, const Key& key, const std::string& message) {
    if (message.size() + id_size + crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES > max_datagram) return {};
    std::vector<unsigned char> packet(id_size + crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES + message.size());
    std::copy(id.begin(), id.end(), packet.begin());
    auto* nonce = packet.data() + id_size;
    randombytes_buf(nonce, crypto_secretbox_NONCEBYTES);
    crypto_secretbox_easy(nonce + crypto_secretbox_NONCEBYTES,
        reinterpret_cast<const unsigned char*>(message.data()), message.size(), nonce, key.data());
    return packet;
}
bool open(const unsigned char* packet, size_t size, const Id& id, const Key& key, std::string& message) {
    if (size < id_size + crypto_secretbox_NONCEBYTES + crypto_secretbox_MACBYTES || size > max_datagram ||
        sodium_memcmp(packet, id.data(), id.size()) != 0) return false;
    const auto* nonce = packet + id_size;
    size_t cipher_size = size - id_size - crypto_secretbox_NONCEBYTES;
    std::vector<unsigned char> plain(cipher_size - crypto_secretbox_MACBYTES);
    if (crypto_secretbox_open_easy(plain.data(), nonce + crypto_secretbox_NONCEBYTES, cipher_size, nonce, key.data()) != 0) return false;
    message.assign(plain.begin(), plain.end()); return true;
}
std::string hex(const unsigned char* data, size_t length) {
    std::string result(length * 2 + 1, '\0');
    sodium_bin2hex(result.data(), result.size(), data, length); result.resize(length * 2); return result;
}
}
