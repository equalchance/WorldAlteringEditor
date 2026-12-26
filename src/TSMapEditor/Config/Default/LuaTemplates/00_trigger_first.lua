-- Title: My first Lua action
-- What it shows: Keep the event in the visual trigger editor. Lua handles only the response.
-- Change: Add action 708 (Run Lua Function) to a trigger. Choose Warn. Try changing 5 to 10.

function Warn()
  Message("The trigger fired!")
  After(5, "FollowUp")
end

function FollowUp()
  Message("Five seconds later.")
end
