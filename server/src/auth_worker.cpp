#include "auth_worker.hpp"
#include <sodium.h>
#include <stdexcept>

AuthWorker::AuthWorker() {
    if (sodium_init() < 0) throw std::runtime_error("libsodium initialization failed");
    char dummy[crypto_pwhash_STRBYTES];
    constexpr char dummy_password[] = "not-a-valid-user-password";
    if (crypto_pwhash_str(dummy,dummy_password,sizeof(dummy_password) - 1,crypto_pwhash_OPSLIMIT_INTERACTIVE,crypto_pwhash_MEMLIMIT_INTERACTIVE) != 0)
        throw std::runtime_error("cannot initialize password verifier");
    dummy_hash_ = dummy; sodium_memzero(dummy,sizeof(dummy));
    thread_ = std::thread(&AuthWorker::run,this);
}
AuthWorker::~AuthWorker() {
    {
        std::lock_guard<std::mutex> lock(mutex_); stopping_ = true;
        for (auto& job : jobs_) sodium_memzero(job.password.data(),job.password.size());
        jobs_.clear();
    }
    cv_.notify_one();
    if (thread_.joinable()) thread_.join();
}
bool AuthWorker::submit(AuthJob job) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (stopping_ || jobs_.size() + (active_ ? 1 : 0) >= 16) { sodium_memzero(job.password.data(),job.password.size()); return false; }
    jobs_.push_back(std::move(job)); cv_.notify_one(); return true;
}
std::vector<AuthResult> AuthWorker::take() {
    std::lock_guard<std::mutex> lock(mutex_); std::vector<AuthResult> out; out.swap(results_); return out;
}
void AuthWorker::run() {
    for (;;) {
        AuthJob job;
        {
            std::unique_lock<std::mutex> lock(mutex_);
            cv_.wait(lock,[&]{ return stopping_ || !jobs_.empty(); });
            if (stopping_) return;
            job = std::move(jobs_.front()); jobs_.pop_front(); active_ = true;
        }
        AuthResult result{job.fd,job.connection,job.registration,false,false,std::move(job.name),{}};
        if (job.registration) {
            char hash[crypto_pwhash_STRBYTES];
            if (crypto_pwhash_str(hash,job.password.data(),job.password.size(),crypto_pwhash_OPSLIMIT_INTERACTIVE,crypto_pwhash_MEMLIMIT_INTERACTIVE) == 0) {
                result.hash = hash; result.valid = true;
            } else result.failed = true;
            sodium_memzero(hash,sizeof(hash));
        } else {
            const std::string& hash = job.account_exists ? job.hash : dummy_hash_;
            bool verified = crypto_pwhash_str_verify(hash.c_str(),job.password.data(),job.password.size()) == 0;
            result.valid = verified && job.account_exists;
        }
        sodium_memzero(job.password.data(),job.password.size());
        {
            std::lock_guard<std::mutex> lock(mutex_); active_ = false; results_.push_back(std::move(result));
        }
    }
}
