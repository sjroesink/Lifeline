UPDATE points SET unit = 'steps'
WHERE dataset = 'daily-summary' AND metric = 'totalSteps' AND unit <> 'steps';
