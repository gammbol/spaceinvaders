#pragma once
#include <map>
#include <string>
class Scores {
public:
    explicit Scores(std::string path);
    bool record_win(const std::string& name);
    const std::map<std::string, unsigned long long>& all() const { return wins_; }
private:
    std::string path_;
    std::map<std::string, unsigned long long> wins_;
};
