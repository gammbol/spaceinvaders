#pragma once
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

struct AuthJob {
    int fd;
    std::uint64_t connection;
    bool registration;
    bool account_exists;
    std::string name, password, hash;
};
struct AuthResult {
    int fd;
    std::uint64_t connection;
    bool registration, valid, failed;
    std::string name, hash;
};
class AuthWorker {
public:
    AuthWorker();
    ~AuthWorker();
    AuthWorker(const AuthWorker&) = delete;
    AuthWorker& operator=(const AuthWorker&) = delete;
    bool submit(AuthJob job);
    std::vector<AuthResult> take();
private:
    void run();
    std::mutex mutex_;
    std::condition_variable cv_;
    std::deque<AuthJob> jobs_;
    std::vector<AuthResult> results_;
    bool stopping_ = false, active_ = false;
    std::string dummy_hash_;
    std::thread thread_;
};
