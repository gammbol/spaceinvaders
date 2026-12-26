#pragma once
#include <array>
#include <cstdint>
#include <string>
#include <vector>
#include <sodium.h>

namespace udp {
constexpr size_t id_size = 8;
constexpr size_t max_datagram = 1200;
using Id = std::array<unsigned char, id_size>;
using Key = std::array<unsigned char, crypto_secretbox_KEYBYTES>;
std::vector<unsigned char> seal(const Id& id, const Key& key, const std::string& message);
bool open(const unsigned char* packet, size_t size, const Id& id, const Key& key, std::string& message);
std::string hex(const unsigned char* data, size_t length);
}
