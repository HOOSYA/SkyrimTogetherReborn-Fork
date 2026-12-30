if is_plat("windows") then
	includes("./TiltedUI")
	includes("./TiltedReverse")
	includes("./TiltedHooks")

	-- TiltedReverse is a third-party submodule we don't push to, so this can't
	-- live in its own xmake.lua. OnException() calls ReleaseCapture; under unity
	-- build that object can get merged with others a dependent needs, pulling
	-- user32 into the link even when that dependent never used OnException before.
	target("TiltedReverse")
		add_syslinks("user32", {public = true})
	target_end()
end

includes("./TiltedConnect")
