
target("TPTests")
    set_kind("binary")
    set_group("Tests")
    add_includedirs(
        ".", "../encoding")
    add_headerfiles("**.h")
    add_files("*.cpp|main.cpp")
    -- main.cpp defines CATCH_CONFIG_MAIN before including catch2/catch.hpp; that only
    -- generates main() on the first inclusion of the header, so it must stay its own
    -- translation unit or unity build can silently drop the test runner's entry point.
    add_files("main.cpp", {unity_ignored = true})
    -- Has no game dependencies, so the client's remote playback timing can be tested here
    add_files("../client/Systems/PlaybackClock.cpp")
    add_deps("SkyrimEncoding")
    add_packages(
        "tiltedcore",
        "hopscotch-map",
        "catch2",
        "mimalloc",
        "glm")
