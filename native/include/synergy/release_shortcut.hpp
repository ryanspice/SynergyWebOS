#pragma once
#include <array>
#include <cstdint>
#include <string_view>

namespace synergy {
// Classic Synergy modifier bits and Linux key codes. Plain Escape and Alt+Tab
// are deliberately unavailable here so navigation is always reachable.
struct ReleaseShortcut {
    std::string_view id;
    std::string_view label;
    uint16_t modifiers;
    int key;
};
inline constexpr std::array release_shortcuts{
    ReleaseShortcut{"alt-escape", "Alt+Escape", 4, 1},
    ReleaseShortcut{"alt-shift-escape", "Alt+Shift+Escape", 5, 1},
    ReleaseShortcut{"alt-f12", "Alt+F12", 4, 88},
    ReleaseShortcut{"ctrl-alt-f12", "Ctrl+Alt+F12", 6, 88},
    ReleaseShortcut{"off", "", 0, 0}
};
inline constexpr auto default_release_shortcut=release_shortcuts.front().id;
inline constexpr const ReleaseShortcut* release_binding(std::string_view id){
    for(const auto& binding:release_shortcuts)if(binding.id==id)return &binding;
    return nullptr;
}
inline constexpr std::string_view next_release_shortcut(std::string_view id){
    for(std::size_t i=0;i<release_shortcuts.size();++i)
        if(release_shortcuts[i].id==id)return release_shortcuts[(i+1)%release_shortcuts.size()].id;
    return default_release_shortcut;
}
}
