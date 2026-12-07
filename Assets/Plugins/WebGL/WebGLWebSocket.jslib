// 웹(WebGL) 빌드 전용 WebSocket.
// 브라우저 안에서는 C#의 ClientWebSocket(.NET 소켓)이 동작하지 않으므로, 브라우저의 WebSocket을 대신 연다.
// C# 쪽은 WebGLClientWebSocket.cs 가 이 함수들을 매 프레임 확인(폴링)해서 ClientWebSocket과 같은 모양으로 감싼다.
var WebGLWebSocketLib = {
  $WGWS: {
    next: 1,
    sockets: {}
  },

  // 접속을 시작하고 소켓 번호를 돌려준다. 열렸는지는 WS_State로 확인한다.
  WS_Connect: function (urlPtr) {
    var url = UTF8ToString(urlPtr);
    var id = WGWS.next++;
    var s = { ws: null, queue: [], offset: 0, lastEnd: 1, wasClean: 1, closeReason: "" };
    WGWS.sockets[id] = s;

    try {
      s.ws = new WebSocket(url);
    } catch (e) {
      console.error("[WebGLWebSocket] 접속 실패: " + url + " : " + e);
      s.wasClean = 0;
      return id;
    }

    s.ws.binaryType = "arraybuffer";

    // 받은 메시지는 UTF-8 바이트로 바꿔 줄을 세워 둔다.
    s.ws.onmessage = function (e) {
      var bytes = (typeof e.data === "string")
        ? new TextEncoder().encode(e.data)
        : new Uint8Array(e.data);
      s.queue.push(bytes);
    };

    s.ws.onerror = function () {
      console.warn("[WebGLWebSocket] 오류: " + url);
    };

    s.ws.onclose = function (e) {
      s.wasClean = e.wasClean ? 1 : 0;
      s.closeReason = e.reason || "";
    };

    return id;
  },

  // 0 연결 중, 1 열림, 2 닫는 중, 3 닫힘 (브라우저 readyState 그대로)
  WS_State: function (id) {
    var s = WGWS.sockets[id];
    if (!s || !s.ws) return 3;
    return s.ws.readyState;
  },

  // 정상 종료였으면 1, 끊겼으면 0
  WS_WasClean: function (id) {
    var s = WGWS.sockets[id];
    if (!s) return 1;
    return s.wasClean;
  },

  // 서버가 닫으며 보낸 이유 문자열 (C# string으로 돌려줌)
  WS_CloseReason: function (id) {
    var s = WGWS.sockets[id];
    var r = s ? s.closeReason : "";
    var size = lengthBytesUTF8(r) + 1;
    var ptr = _malloc(size);
    stringToUTF8(r, ptr, size);
    return ptr;
  },

  // 줄 맨 앞 메시지를 ptr에 최대 cap 바이트 복사한다. 복사한 바이트 수, 받은 게 없으면 -1.
  // 메시지가 cap보다 길면 나머지는 다음 호출에서 이어서 준다.
  WS_Receive: function (id, ptr, cap) {
    var s = WGWS.sockets[id];
    if (!s || s.queue.length === 0) return -1;

    var msg = s.queue[0];
    var n = Math.min(cap, msg.length - s.offset);
    HEAPU8.set(msg.subarray(s.offset, s.offset + n), ptr);
    s.offset += n;

    if (s.offset >= msg.length) {
      s.queue.shift();
      s.offset = 0;
      s.lastEnd = 1;
    } else {
      s.lastEnd = 0;
    }
    return n;
  },

  // 바로 앞 WS_Receive가 메시지 끝 조각이었으면 1
  WS_LastEnd: function (id) {
    var s = WGWS.sockets[id];
    if (!s) return 1;
    return s.lastEnd;
  },

  WS_Send: function (id, textPtr) {
    var s = WGWS.sockets[id];
    if (!s || !s.ws || s.ws.readyState !== 1) return 0;
    s.ws.send(UTF8ToString(textPtr));
    return 1;
  },

  WS_Close: function (id, code, reasonPtr) {
    var s = WGWS.sockets[id];
    if (!s || !s.ws) return;
    if (s.ws.readyState === 0 || s.ws.readyState === 1) {
      s.ws.close(code, UTF8ToString(reasonPtr));
    }
  },

  // 닫고 번호를 지운다.
  WS_Free: function (id) {
    var s = WGWS.sockets[id];
    if (!s) return;
    if (s.ws && (s.ws.readyState === 0 || s.ws.readyState === 1)) {
      s.ws.close(1000, "");
    }
    delete WGWS.sockets[id];
  }
};

autoAddDeps(WebGLWebSocketLib, "$WGWS");
mergeInto(LibraryManager.library, WebGLWebSocketLib);
