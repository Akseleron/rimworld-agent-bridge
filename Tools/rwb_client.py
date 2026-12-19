"""Create, list or revoke a scoped session descriptor using the primary descriptor."""
import argparse
import json
import os
from pathlib import Path

import rwb


def admin(action, **args):
    result = rwb.call(dict(cmd='client-key', action=action, requireCore=True, **args))
    if not result.get('ok'):
        raise SystemExit(result.get('error', 'key management failed'))
    return result['result']


def issue(path, profile, minutes):
    data = admin('issue', profile=profile, minutes=minutes)
    try:
        with open(path, 'x', encoding='utf-8', opener=lambda p, flags: os.open(p, flags, 0o600)) as stream:
            json.dump(data, stream)
    except BaseException:
        admin('revoke', id=data['id'])
        raise
    return {k: data[k] for k in ('id', 'profile', 'expires')}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='action', required=True)
    create = commands.add_parser('issue')
    create.add_argument('path', type=Path)
    create.add_argument('--profile', choices=['observer', 'player'], default='observer')
    create.add_argument('--minutes', type=int, default=60)
    commands.add_parser('list')
    commands.add_parser('revoke').add_argument('id')
    args = parser.parse_args()
    if args.action == 'issue':
        result = issue(args.path, args.profile, args.minutes)
    elif args.action == 'revoke':
        result = admin('revoke', id=args.id)
    else:
        result = admin('list')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
