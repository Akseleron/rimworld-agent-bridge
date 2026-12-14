"""Messages API backend for rwb_agent.py (official Anthropic SDK: pip install anthropic).

Manual tool loop on the Messages API: append-only history (thinking and compaction blocks are passed back
unchanged), server-side compaction for long games and automatic prompt caching."""

MODEL = 'claude-opus-5-5'


def create_client():
    import anthropic
    return anthropic.Anthropic()


def loop(a, log, prompt, tool_desc, tool_schema, run_tool, client=None, max_idle_turns=3):
    if client is None: client = create_client()
    model = a.model or MODEL
    tools = [{'name': 'rimworld', 'description': tool_desc, 'input_schema': tool_schema}]
    messages = [{'role': 'user', 'content': a.goal}]
    steps = idle = 0
    while steps < a.steps:
        response = client.beta.messages.create(
            model=model,
            max_tokens=16000,
            system=prompt,
            tools=tools,
            messages=messages,
            output_config={'effort': a.effort},
            cache_control={'type': 'ephemeral'},           # caches the growing prefix every turn
            betas=['compact-2026-01-12'],
            context_management={'edits': [{'type': 'compact_20260112'}]},
        )
        messages.append({'role': 'assistant', 'content': response.content})
        for b in response.content:
            if b.type == 'text' and b.text: log('say', text=b.text)
        if response.stop_reason == 'refusal':
            log('say', text='[the model declined this turn]'); break
        calls = [b for b in response.content if b.type == 'tool_use']
        if response.stop_reason == 'max_tokens' and calls:
            raise SystemExit('stopped: model reply was cut off during a tool call')
        if not calls:
            idle += 1
            if idle >= max_idle_turns:
                raise SystemExit('stopped after repeated replies without tool calls')
            messages.append({'role': 'user', 'content': 'Continue playing: take a snapshot, decide, act, advance time.'})
            continue
        idle = 0
        results = []
        for c in calls[:a.steps - steps]:
            inp = c.input if c.name == 'rimworld' and isinstance(c.input, dict) else {}
            out = run_tool(inp.get('cmd'), inp.get('args'), 'agent:' + model)
            log('tool', cmd=inp.get('cmd'), args=inp.get('args'), result=out)
            results.append({'type': 'tool_result', 'tool_use_id': c.id, 'content': out, 'is_error': '"ok":false' in out[:20]})
            steps += 1
        messages.append({'role': 'user', 'content': results})   # all results of one turn in a single message
