import json
import os
import socket
import subprocess
import sys
import tempfile
import time

class Client:
    def __init__(self, port):
        self.sock = socket.create_connection(('127.0.0.1', port), timeout=3)
        self.file = self.sock.makefile('rb')
        self.expect('hello')
    def send(self, **msg):
        self.sock.sendall((json.dumps(msg)+'\n').encode())
    def expect(self, kind):
        while True:
            line = self.file.readline()
            assert line, f'connection closed while waiting for {kind}'
            value = json.loads(line)
            if value['type'] == kind:
                return value
            assert value['type'] == 'state', value
    def close(self):
        self.file.close()
        self.sock.close()

def launch(executable, path):
    sock = socket.socket(); sock.bind(('127.0.0.1', 0)); port = sock.getsockname()[1]; sock.close()
    proc = subprocess.Popen([executable, str(port), path], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    assert 'Listening' in proc.stdout.readline()
    return proc, port

def stop(proc):
    proc.terminate(); proc.wait(timeout=3)
    logs = proc.stderr.read()
    assert proc.returncode == 0, logs
    return logs

def main():
    with tempfile.TemporaryDirectory() as tmp:
        path = os.path.join(tmp, 'scores.json')
        proc, port = launch(sys.argv[1], path)
        try:
            a,b,c,d = [Client(port) for _ in range(4)]
            a.sock.sendall(b'{"type":"log'); a.sock.sendall(b'in","name":"Alice"}\n')
            assert a.expect('logged_in')['name'] == 'Alice'
            for cl, name in [(b,'Bob'),(c,'Carol'),(d,'Dave')]:
                cl.send(type='login', name=name); cl.expect('logged_in')
            a.send(type='create_room'); first = a.expect('room_created')['room_id']
            c.send(type='create_room'); second = c.expect('room_created')['room_id']
            b.send(type='list_rooms'); assert {r['id'] for r in b.expect('rooms')['rooms']} == {first,second}
            b.send(type='join_room', room_id=first)
            assert a.expect('match_start')['you'] == 0
            assert b.expect('match_start')['you'] == 1
            d.send(type='join_room', room_id=second)
            c.expect('match_start'); d.expect('match_start')
            a.send(type='input', move=4, fire=True); assert a.expect('error')['code'] == 'invalid_request'
            b.send(type='leave_room'); assert b.expect('match_end')['winner'] == 0; b.expect('left_room')
            assert a.expect('match_end')['reason'] == 'forfeit'
            d.close(); assert c.expect('match_end')['reason'] == 'disconnect'
            a.send(type='scores'); assert a.expect('scores')['scores'] == [{'name':'Alice','wins':1},{'name':'Carol','wins':1}]
            for cl in (a,b,c): cl.close()
        finally:
            logs = stop(proc)
        for event in ('server_started', 'connected', 'login', 'room_created', 'list_rooms',
                      'match_started', 'request_rejected', 'room_left', 'match_finished',
                      'disconnected', 'scores_requested', 'server_stopped'):
            assert event in logs, f'missing log event: {event}\n{logs}'
        assert 'reason=forfeit' in logs and 'reason=disconnect' in logs
        assert 'winner=Alice' in logs and 'score_saved=true' in logs
        proc, port = launch(sys.argv[1],path)
        try:
            a = Client(port); a.send(type='login',name='Alice'); a.expect('logged_in')
            a.send(type='scores'); assert a.expect('scores')['scores'][0] == {'name':'Alice','wins':1}
            a.close()
        finally: stop(proc)

if __name__ == '__main__': main()
