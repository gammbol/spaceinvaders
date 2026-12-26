#include "game.hpp"
#include "bot.hpp"
#include <cassert>
#include <iostream>
using namespace game;
int main() {
    Match m;
    assert(m.players[0].lives == 3 && m.barriers.size() == 12);
    m.players[0].input.move = -1;
    for (int i = 0; i < 100; ++i) m.step();
    assert(m.players[0].x == player_width/2);
    m.players[0].input = {1, true};
    for (int i = 0; i < 20; ++i) m.step();
    assert(!m.projectiles.empty());
    Match b;
    auto& barrier = b.barriers[0];
    b.projectiles.push_back({barrier.x,barrier.y-15,0}); b.step();
    assert(barrier.hp == 2 && b.projectiles.empty());
    Match hit; hit.barriers.clear(); hit.players[1].lives = 1;
    hit.projectiles.push_back({hit.players[1].x,hit.players[1].y-15,0}); hit.step();
    assert(hit.winner == 0 && hit.players[1].lives == 0);
    Match draw; draw.barriers.clear(); draw.players[0].lives = draw.players[1].lives = 1;
    draw.projectiles.push_back({draw.players[1].x,draw.players[1].y-15,0});
    draw.projectiles.push_back({draw.players[0].x,draw.players[0].y+15,1}); draw.step();
    assert(draw.winner == -1);
    Match battle; battle.players[0].input.fire = true;
    for (int i = 0; i < 300 && battle.winner == -2; ++i) battle.step();
    assert(battle.winner == 0 && battle.players[1].lives == 0);
    Match bot;
    bot.players[0].x = 600;
    auto aim = bot_input(bot, 1);
    assert(aim.move == 1 && aim.fire);
    bot.projectiles.push_back({bot.players[1].x, bot.players[1].y - 50, 0});
    auto dodge = bot_input(bot, 1);
    assert(dodge.move == -1 && dodge.fire);
    Match bot_match;
    for (int i = 0; i < 300 && bot_match.winner == -2; ++i) {
        bot_match.players[1].input = bot_input(bot_match, 1);
        bot_match.step();
    }
    assert(bot_match.winner == 1);
    std::cout << "game tests passed\n";
}
