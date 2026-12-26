#pragma once
#include "game.hpp"

namespace game {
// Produces the same input a human player can send; the match applies all rules.
Input bot_input(const Match& match, int slot);
}
