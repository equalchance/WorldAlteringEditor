-- Title: Ambush When Player Approaches
-- What it shows: Watches an area with WhenNear and sends a hidden team to attack whoever enters.
-- Change: Replace waypoint 12 (watch point), waypoint 14 (spawn point), "Nod" (entering house), and "Hidden Tanks" (team name).

function Start()
  WhenNear(12, 6, "Nod", "TriggerAmbush")
end

function TriggerAmbush(unit)
  local tanks = SendTeam("Hidden Tanks", 14)
  for _, tank in ipairs(tanks) do
    tank:Attack(unit)
  end
end
