#pragma once
#include <array>
#include <vector>

namespace game {
constexpr double width = 800, height = 600;
constexpr double player_width = 40, player_height = 20;
constexpr double projectile_width = 6, projectile_height = 12;
constexpr double barrier_width = 50, barrier_height = 15;
constexpr double tick_seconds = 0.05;
struct Input { int move = 0; bool fire = false; };
struct Player { double x, y; int lives = 3; Input input; double cooldown = 0; };
struct Projectile { double x, y; int owner; };
struct Barrier { double x, y; int hp = 3; };
class Match {
public:
    Match();
    void step();
    std::array<Player, 2> players;
    std::vector<Projectile> projectiles;
    std::vector<Barrier> barriers;
    // -2: ongoing, -1: draw, 0/1: winner.
    int winner = -2;
    unsigned long long tick = 0;
};
}
