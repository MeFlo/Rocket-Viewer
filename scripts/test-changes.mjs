import { spawnSync } from 'node:child_process';

const files = ['test/', 'windows/RocketViewer.Checks/', '.github/workflows/', '.github/CODEOWNERS',
  'scripts/test-changes.mjs', 'package.json', 'AGENTS.md'];
const result = spawnSync('git', ['-c','status.renames=false','status','--porcelain','--untracked-files=all','--',...files],
  {encoding:'utf8'});
if (result.status !== 0) {
  console.warn('Hinweis: Git konnte Änderungen an Tests nicht prüfen.');
} else if (result.stdout.trim()) {
  console.warn('ACHTUNG · Tests oder Testkonfiguration geändert. Bitte Sollwerte und Testumfang prüfen.');
  console.warn(result.stdout.trimEnd());
}
