#include "game.hpp"
#include <algorithm>
#include <cmath>

namespace game {
namespace {
bool overlap(double ax, double ay, double aw, double ah, double bx, double by, double bw, double bh) {
    return std::abs(ax-bx) * 2 < aw+bw && std::abs(ay-by) * 2 < ah+bh;
}
}
Match::Match() : players{{{400, 40, 3, {}, 0}, {400, 560, 3, {}, 0}}} {
    for (double y : {200.0, 400.0})
        for (double x : {150.0, 250.0, 350.0, 450.0, 550.0, 650.0})
            barriers.push_back({x, y, 3});
}
void Match::step() {
    if (winner != -2) return;
    ++tick;
    for (int i = 0; i < 2; ++i) {
        auto& p = players[i];
        p.x = std::clamp(p.x + p.input.move * 240 * tick_seconds, player_width / 2, width - player_width / 2);
        p.cooldown = std::max(0.0, p.cooldown - tick_seconds);
        if (p.input.fire && p.cooldown <= 1e-9) {
            projectiles.push_back({p.x, p.y + (i == 0 ? 1 : -1) * (player_height + projectile_height) / 2, i});
            p.cooldown = 0.4;
        }
    }
    std::vector<Projectile> remaining;
    for (auto shot : projectiles) {
        shot.y += (shot.owner == 0 ? 1 : -1) * 300 * tick_seconds;
        bool hit = false;
        for (auto& b : barriers) {
            if (b.hp > 0 && overlap(shot.x, shot.y, projectile_width, projectile_height, b.x, b.y, barrier_width, barrier_height)) {
                --b.hp; hit = true; break;
            }
        }
        auto& target = players[1-shot.owner];
        if (!hit && overlap(shot.x, shot.y, projectile_width, projectile_height, target.x, target.y, player_width, player_height)) {
            target.lives = std::max(0, target.lives - 1); hit = true;
        }
        if (!hit && shot.y + projectile_height/2 >= 0 && shot.y - projectile_height/2 <= height) remaining.push_back(shot);
    }
    projectiles = std::move(remaining);
    if (players[0].lives <= 0 || players[1].lives <= 0)
        winner = players[0].lives <= 0 && players[1].lives <= 0 ? -1 : players[0].lives <= 0 ? 1 : 0;
}
}
