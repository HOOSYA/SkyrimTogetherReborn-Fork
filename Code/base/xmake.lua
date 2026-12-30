
target("BaseLib")
    add_configfiles("BuildInfo.h.in")
    set_kind("static")
    set_group("common")
    add_includedirs(".", "../", "../../build", {public = true})
    if is_plat("windows") then
        -- TaskDialog.cpp calls TaskDialogIndirect; under unity build this object
        -- can get merged with others a dependent needs, pulling comctl32 into the
        -- link even when that dependent never used TaskDialog before.
        add_syslinks("comctl32", {public = true})
    end
    add_headerfiles("**.h")
    add_files("**.cpp")
    add_packages(
        "tiltedcore",
        "hopscotch-map", 
        "gtest",
        "spdlog")
