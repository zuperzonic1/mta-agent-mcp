local pendingRequests = {}
local requestTtlMs = 60000

local function playerNames()
	local names = {}
	for _, player in ipairs(getElementsByType("player")) do
		names[#names + 1] = getPlayerName(player)
	end
	table.sort(names)
	return names
end

local function resolvePlayer(query)
	if type(query) ~= "string" or query == "" then
		return nil
	end

	local players = getElementsByType("player")

	for _, player in ipairs(players) do
		if getPlayerName(player) == query then
			return player
		end
	end

	for _, player in ipairs(players) do
		local account = getPlayerAccount(player)
		if account and not isGuestAccount(account) and getAccountName(account) == query then
			return player
		end
	end

	local needle = string.lower(query)
	for _, player in ipairs(players) do
		if string.find(string.lower(getPlayerName(player)), needle, 1, true) then
			return player
		end
	end

	return nil
end

local function pruneRequests()
	local now = getTickCount()
	for requestId, request in pairs(pendingRequests) do
		if now - request.createdAt > requestTtlMs then
			pendingRequests[requestId] = nil
		end
	end
end

local function playerLoaded(player)
	if type(isPlayerLoaded) ~= "function" then
		return true
	end

	return isPlayerLoaded(player) ~= false
end

-- The client answers on this event. Only accept answers from the player the
-- request was sent to, and only while that request is still pending.
addEvent("debugCompanion:clientResult", true)
addEventHandler("debugCompanion:clientResult", root, function(requestId, success, payload, elapsedMs)
	if type(requestId) ~= "string" then
		return
	end

	if not isElement(source) or getElementType(source) ~= "player" then
		return
	end

	local request = pendingRequests[requestId]
	if not request or request.status ~= "pending" then
		return
	end

	if request.playerSerial ~= getPlayerSerial(source) then
		return
	end

	request.status = "done"
	request.success = success == true
	request.completedAt = getTickCount()
	request.elapsedMs = tonumber(elapsedMs) or (request.completedAt - request.createdAt)

	if request.success then
		request.result = tostring(payload or "")
	else
		request.error = tostring(payload or "client-side execution failed")
	end
end)

-- Starts a correlated client request and returns immediately. The MCP polls
-- httpGetClientResponse, so a client that is loading or frozen can never block
-- the HTTP export.
function httpRunClient(playerQuery, code, timeoutMs)
	if not verifyApiKey() then
		return "Unauthorised"
	end

	if type(code) ~= "string" or code == "" then
		return toJSON({ ok = false, error = "code_required" })
	end

	local target = resolvePlayer(playerQuery)
	if not target then
		return toJSON({
			ok = false,
			error = "player_not_found",
			query = tostring(playerQuery or ""),
			online = playerNames()
		})
	end

	if not playerLoaded(target) then
		return toJSON({
			ok = false,
			error = "player_not_loaded",
			player = getPlayerName(target),
			serial = getPlayerSerial(target)
		})
	end

	timeoutMs = tonumber(timeoutMs) or 5000
	timeoutMs = math.max(250, math.min(timeoutMs, 30000))

	pruneRequests()

	local requestId = string.format(
		"%s-%d-%d",
		string.sub(getPlayerSerial(target), 1, 12),
		getTickCount(),
		math.random(100000, 999999)
	)

	pendingRequests[requestId] = {
		status = "pending",
		playerName = getPlayerName(target),
		playerSerial = getPlayerSerial(target),
		createdAt = getTickCount(),
		timeoutMs = timeoutMs
	}

	triggerClientEvent("debugCompanion:runCode", target, requestId, code)

	return toJSON({
		ok = true,
		requestId = requestId,
		player = getPlayerName(target),
		serial = getPlayerSerial(target),
		timeoutMs = timeoutMs
	})
end

function httpGetClientResponse(requestId)
	if not verifyApiKey() then
		return "Unauthorised"
	end

	if type(requestId) ~= "string" or requestId == "" then
		return toJSON({ ok = false, error = "request_id_required" })
	end

	pruneRequests()

	local request = pendingRequests[requestId]
	if not request then
		return toJSON({
			ok = true,
			status = "unknown",
			requestId = requestId,
			reason = "not_found_or_expired"
		})
	end

	local now = getTickCount()
	local elapsedMs = now - request.createdAt

	if request.status == "pending" and elapsedMs >= request.timeoutMs then
		request.status = "timeout"
		request.completedAt = now
	end

	if request.status == "pending" then
		return toJSON({
			ok = true,
			status = "pending",
			requestId = requestId,
			player = request.playerName,
			elapsedMs = elapsedMs,
			timeoutMs = request.timeoutMs
		})
	end

	if request.status == "timeout" then
		return toJSON({
			ok = true,
			status = "timeout",
			requestId = requestId,
			player = request.playerName,
			elapsedMs = elapsedMs,
			timeoutMs = request.timeoutMs
		})
	end

	local response = {
		ok = true,
		status = "done",
		requestId = requestId,
		player = request.playerName,
		success = request.success == true,
		elapsedMs = request.elapsedMs or elapsedMs
	}

	if request.success then
		response.result = request.result or ""
	else
		response.error = request.error or "client-side execution failed"
	end

	return toJSON(response)
end
