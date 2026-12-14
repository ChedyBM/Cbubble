// Claude Code status line for Cbubble.
// Claude Code pipes its status JSON to this script; the rate-limit part is saved to
// ~/.claude/cbubble-usage.json, which the Cbubble widget reads. No token, no network.
// Registered in ~/.claude/settings.json as:
//   "statusLine": { "type": "command", "command": "node C:/work/Cbubble/statusline.js" }
const fs = require('fs');
const os = require('os');
const path = require('path');

let input = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', chunk => (input += chunk));
process.stdin.on('end', () => {
  let status = {};
  try {
    status = JSON.parse(input);
  } catch {
    return;
  }

  const limits = status.rate_limits;
  if (limits && (limits.five_hour || limits.seven_day)) {
    try {
      const home = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
      const file = path.join(home, 'cbubble-usage.json');
      const temp = `${file}.${process.pid}.tmp`;
      fs.writeFileSync(temp, JSON.stringify({ saved_at: Date.now(), rate_limits: limits }));
      fs.renameSync(temp, file); // replaced in one step: the widget never reads half a file
    } catch {
      // Never break the status line over a failed save.
    }
  }

  // What the terminal shows: model, then the two windows.
  const parts = [];
  if (status.model && status.model.display_name) parts.push(status.model.display_name);
  const pct = w => (w && typeof w.used_percentage === 'number' ? `${Math.round(w.used_percentage)}%` : null);
  if (limits) {
    if (pct(limits.five_hour)) parts.push(`5h ${pct(limits.five_hour)}`);
    if (pct(limits.seven_day)) parts.push(`7d ${pct(limits.seven_day)}`);
  }
  process.stdout.write(parts.join(' · '));
});
