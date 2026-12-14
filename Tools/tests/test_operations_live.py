#!/usr/bin/env python3
"""Проверка журнала долгих команд в главном меню без изменения сохранений и колонии."""
import json
import sys
from pathlib import Path
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Tools'))
import rwb

CODE = r'''
using System; using System.Collections.Generic; using AgentBridge;
public static class Script {
 static bool accepted; static int cleaned;
 public static object Run(Dictionary<string,object> args) {
  string mode=(string)args["mode"];
  if(mode=="complete")return new Pending(()=>new {done=true},5,()=>"timeout");
  if(mode=="blocked")return new Pending(()=>new {blocked="synthetic-confirmation"},5,()=>"timeout") {ObserveAfterReply=()=>accepted?"completed":null};
  if(mode=="accept") {accepted=true; return "accepted";}
  if(mode=="timeout")return new Pending(()=>null,0.05,()=>new {timedOut=true});
  if(mode=="error")return new Pending(()=>throw new InvalidOperationException("synthetic pending failure"),5,()=>{cleaned++;return "cleaned";});
  return cleaned;
 }
}'''

def main():
    state = rwb.call({'cmd': 'state'})
    if not state.get('ok') or state['result'].get('programState') != 'Entry':
        raise SystemExit('main menu required')
    dll, errors = rwb.compile_snippet(CODE)
    if errors:
        raise SystemExit(str(errors))
    def run(mode):
        return rwb.call({'cmd': 'exec', 'dll': str(dll), 'args': {'mode': mode}})
    def state_of(result):
        journal = rwb.call({'cmd': 'operations', 'id': result['operation']})
        assert journal.get('ok'), journal
        return journal['result']['entries'][0]['state']
    complete = run('complete')
    assert complete.get('ok') and state_of(complete) == 'completed', complete
    blocked = run('blocked')
    assert blocked.get('ok') and state_of(blocked) == 'waiting-confirmation', blocked
    assert run('accept').get('ok')
    assert state_of(blocked) == 'completed'
    timeout = run('timeout')
    assert timeout.get('ok') and state_of(timeout) == 'timed-out', timeout
    failed = run('error')
    assert not failed.get('ok') and state_of(failed) == 'error', failed
    cleanup = run('cleanup')
    assert cleanup.get('ok') and cleanup['result'] == 1, cleanup
    print(json.dumps({'ok': True, 'checks': ['completion', 'confirmation wait and completion', 'timeout', 'poll failure state', 'failure cleanup exactly once']}, ensure_ascii=False))

if __name__ == '__main__':
    main()
