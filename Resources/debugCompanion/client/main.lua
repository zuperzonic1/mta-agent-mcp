local function formatResults(results)
	local resultsString = ""
	local first = true
	for i = 2, #results do
		if first then
			first = false
		else
			resultsString = resultsString .. ", "
		end

		local resultType = type(results[i])
		if isElement(results[i]) then
			resultType = "element:" .. getElementType(results[i])
		end

		resultsString = resultsString .. tostring(results[i]) .. " [" .. resultType .. "]"
	end

	return "Command results: " .. resultsString
end

-- Server triggers this event for one player; the result is sent back through
-- the correlated debugCompanion:clientResult event. Execution happens on this
-- client only and uses the normal client Lua sandbox.
addEvent("debugCompanion:runCode", true)
addEventHandler("debugCompanion:runCode", root, function(requestId, code)
	if type(requestId) ~= "string" or type(code) ~= "string" then
		return
	end

	local startedAt = getTickCount()

	local function respond(success, payload)
		triggerServerEvent(
			"debugCompanion:clientResult",
			requestId,
			success,
			payload,
			getTickCount() - startedAt
		)
	end

	local notReturned
	local commandFunction, errorMessage = loadstring("return " .. code)
	if errorMessage then
		notReturned = true
		commandFunction, errorMessage = loadstring(code)
	end

	if errorMessage then
		respond(false, tostring(errorMessage))
		return
	end

	local results = { pcall(commandFunction) }
	if not results[1] then
		respond(false, tostring(results[2]))
		return
	end

	if not notReturned then
		respond(true, formatResults(results))
		return
	end

	respond(true, "Command executed!")
end)
