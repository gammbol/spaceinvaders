#include "bot.hpp"
#include <cmath>

namespace game {
Input bot_input(const Match& match, int slot) {
    const auto& bot = match.players[slot];
    const auto& opponent = match.players[1 - slot];
    for (const auto& shot : match.projectiles) {
        double distance = slot == 0 ? shot.y - bot.y : bot.y - shot.y;
        if (shot.owner != slot && distance > 0 && distance < 110 &&
            std::abs(shot.x - bot.x) < (player_width + projectile_width) / 2 + 8) {
            int direction = shot.x < width / 2 ? 1 : -1;
            return {direction, true};
        }
    }
    double delta = opponent.x - bot.x;
    return {delta > 12 ? 1 : delta < -12 ? -1 : 0, true};
}
}
