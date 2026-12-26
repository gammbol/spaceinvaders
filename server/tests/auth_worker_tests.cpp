#include "auth_worker.hpp"
#include <cassert>
#include <chrono>
#include <thread>

int main() {
    AuthWorker worker;
    assert(worker.submit({12,1,true,false,"Alice","passphrase123",{}}));
    std::vector<AuthResult> out;
    for (int i = 0; i < 500 && out.empty(); ++i) { std::this_thread::sleep_for(std::chrono::milliseconds(10)); out = worker.take(); }
    assert(out.size() == 1 && out[0].valid && !out[0].hash.empty());
    auto hash = out[0].hash;
    assert(worker.submit({12,1,false,true,"Alice","passphrase123",hash}));
    assert(worker.submit({13,2,false,true,"Alice","wrongphrase",hash}));
    int seen = 0;
    for (int i = 0; i < 1000 && seen < 2; ++i) {
        std::this_thread::sleep_for(std::chrono::milliseconds(10));
        for (const auto& result : worker.take()) {
            assert(result.valid == (result.fd == 12)); ++seen;
        }
    }
    assert(seen == 2);
}
