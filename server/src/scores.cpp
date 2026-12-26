#include "scores.hpp"
#include <json-c/json.h>
#include <cerrno>
#include <climits>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <unistd.h>

Scores::Scores(std::string path) : path_(std::move(path)) {
    errno = 0;
    std::ifstream in(path_);
    if (!in) {
        if (errno == ENOENT) return;
        throw std::runtime_error("cannot open scores file: " + path_);
    }
    std::string data((std::istreambuf_iterator<char>(in)), {});
    if (in.bad()) throw std::runtime_error("cannot read scores file: " + path_);
    json_tokener* tok = json_tokener_new();
    if (!tok) throw std::runtime_error("cannot allocate JSON parser");
    json_tokener_set_flags(tok, JSON_TOKENER_STRICT);
    json_object* obj = json_tokener_parse_ex(tok, data.c_str(), static_cast<int>(data.size()) + 1);
    bool valid = json_tokener_get_error(tok) == json_tokener_success && obj && json_object_is_type(obj, json_type_object);
    json_tokener_free(tok);
    if (!valid) { if (obj) json_object_put(obj); throw std::runtime_error("invalid scores file: " + path_); }
    json_object_object_foreach(obj, key, value) {
        if (!json_object_is_type(value, json_type_int) || json_object_get_int64(value) < 0) {
            json_object_put(obj); throw std::runtime_error("invalid score in " + path_);
        }
        wins_[key] = static_cast<unsigned long long>(json_object_get_int64(value));
    }
    json_object_put(obj);
}
bool Scores::record_win(const std::string& name) {
    auto next = wins_;
    auto& count = next[name];
    if (count >= static_cast<unsigned long long>(LLONG_MAX)) return false;
    ++count;
    json_object* root = json_object_new_object();
    for (const auto& [key, value] : next) json_object_object_add(root, key.c_str(), json_object_new_int64(static_cast<int64_t>(value)));
    std::string data = json_object_to_json_string_ext(root, JSON_C_TO_STRING_PLAIN);
    json_object_put(root);
    std::string temp = path_ + ".tmp." + std::to_string(getpid());
    { std::ofstream out(temp, std::ios::trunc | std::ios::binary);
      out << data << '\n'; out.close();
      if (!out) { std::remove(temp.c_str()); return false; } }
    if (std::rename(temp.c_str(), path_.c_str()) != 0) { std::remove(temp.c_str()); return false; }
    wins_ = std::move(next);
    return true;
}
