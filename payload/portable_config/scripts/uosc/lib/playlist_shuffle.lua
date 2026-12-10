-- simplified_mpv adaptations to the uosc 5.13.0 distribution, 2026-12-10.
-- Keep mpv's visible playlist intact. Entry IDs survive moves and also
-- distinguish two occurrences of the same file.
local shuffle = {}
local seen, failed, history, cursor

function shuffle.reset()
	seen, failed, history, cursor = {}, {}, {}, 0
end

function shuffle.remember(id)
	if not id or history[cursor] == id then return end
	for index = #history, cursor + 1, -1 do history[index] = nil end
	cursor = cursor + 1
	history[cursor] = id
	seen[id] = true
end

function shuffle.failed(id)
	if id then failed[id] = true end
end

function shuffle.loaded(id)
	if id then failed[id] = nil end
end

function shuffle.navigate(delta)
	local entries = mp.get_property_native('playlist', {})
	if #entries == 0 then return false end
	local positions, remaining, playable = {}, {}, {}
	for i, entry in ipairs(entries) do
		local id = entry.id
		positions[id] = i - 1
		if not failed[id] then
			playable[#playable + 1] = id
			if not seen[id] then remaining[#remaining + 1] = id end
		end
	end

	local step = cursor + delta
	while history[step] do
		local id = history[step]
		if positions[id] and not failed[id] then
			cursor = step
			return mp.commandv('playlist-play-index', positions[id])
		end
		step = step + delta
	end
	if delta < 0 or #playable == 0 then return false end

	if #remaining == 0 then
		local loop = mp.get_property('loop-playlist')
		local rounds = tonumber(loop)
		if loop ~= 'inf' and loop ~= 'force' and (not rounds or rounds <= 1) then return false end
		if rounds then mp.set_property_number('loop-playlist', rounds - 1) end
		seen = {}
		remaining = playable
		if #remaining > 1 then
			for i, id in ipairs(remaining) do
				if id == history[cursor] then table.remove(remaining, i) break end
			end
		end
		-- Keep the last round available to the Previous button.
		local expired = cursor - #entries
		if expired > 0 then
			local recent = {}
			for i = expired + 1, cursor do recent[#recent + 1] = history[i] end
			history, cursor = recent, #recent
		end
	end

	local id = remaining[math.random(#remaining)]
	shuffle.remember(id)
	seen[id] = true
	return mp.commandv('playlist-play-index', positions[id])
end

shuffle.reset()
math.randomseed(os.time() + require('mp.utils').getpid())
return shuffle
