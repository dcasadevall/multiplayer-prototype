// Minimal WebSocket bridge for Unity WebGL.
//
// Browsers give WebGL builds no UDP sockets, so the C# WebSocket transport calls into
// these functions instead. Each connection is an integer handle; received frames are
// queued here and pulled one at a time by the polling C# side, which keeps all game
// logic on the single WebGL thread.
mergeInto(LibraryManager.library, {
  $WebSocketBridgeState: {
    sockets: {},
    nextHandle: 1,
  },

  WebSocketBridgeConnect__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeConnect: function (urlPtr) {
    var url = UTF8ToString(urlPtr);
    var handle = WebSocketBridgeState.nextHandle++;
    var entry = { socket: null, inbox: [], state: 0, closeReason: '' };
    WebSocketBridgeState.sockets[handle] = entry;

    try {
      var socket = new WebSocket(url);
      socket.binaryType = 'arraybuffer';
      entry.socket = socket;

      socket.onopen = function () { entry.state = 1; };
      socket.onmessage = function (event) {
        if (typeof event.data === 'string') { return; }
        entry.inbox.push(new Uint8Array(event.data));
      };
      socket.onerror = function () {
        if (entry.state !== 2) { entry.closeReason = 'WebSocket error'; }
      };
      socket.onclose = function (event) {
        entry.state = 2;
        if (!entry.closeReason) {
          entry.closeReason = 'Closed (code ' + event.code + (event.reason ? ', ' + event.reason : '') + ')';
        }
      };
    } catch (e) {
      entry.state = 2;
      entry.closeReason = 'Connect threw: ' + e;
    }

    return handle;
  },

  // 0 = connecting, 1 = open, 2 = closed
  WebSocketBridgeGetState__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeGetState: function (handle) {
    var entry = WebSocketBridgeState.sockets[handle];
    return entry ? entry.state : 2;
  },

  WebSocketBridgeSend__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeSend: function (handle, dataPtr, length) {
    var entry = WebSocketBridgeState.sockets[handle];
    if (!entry || entry.state !== 1) { return 0; }
    try {
      entry.socket.send(HEAPU8.subarray(dataPtr, dataPtr + length));
      return 1;
    } catch (e) {
      return 0;
    }
  },

  // Byte length of the next queued frame, or -1 when the queue is empty.
  WebSocketBridgePeekSize__deps: ['$WebSocketBridgeState'],
  WebSocketBridgePeekSize: function (handle) {
    var entry = WebSocketBridgeState.sockets[handle];
    if (!entry || entry.inbox.length === 0) { return -1; }
    return entry.inbox[0].length;
  },

  // Copies the next frame into the supplied buffer and removes it from the queue.
  WebSocketBridgeReceive__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeReceive: function (handle, bufferPtr, bufferLength) {
    var entry = WebSocketBridgeState.sockets[handle];
    if (!entry || entry.inbox.length === 0) { return -1; }
    var frame = entry.inbox[0];
    if (frame.length > bufferLength) { return -1; }
    HEAPU8.set(frame, bufferPtr);
    entry.inbox.shift();
    return frame.length;
  },

  WebSocketBridgePendingSend__deps: ['$WebSocketBridgeState'],
  WebSocketBridgePendingSend: function (handle) {
    var entry = WebSocketBridgeState.sockets[handle];
    if (!entry || !entry.socket) { return 0; }
    return entry.socket.bufferedAmount;
  },

  WebSocketBridgeGetCloseReason__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeGetCloseReason: function (handle) {
    var entry = WebSocketBridgeState.sockets[handle];
    var reason = entry ? (entry.closeReason || '') : 'Unknown handle';
    var size = lengthBytesUTF8(reason) + 1;
    var ptr = _malloc(size);
    stringToUTF8(reason, ptr, size);
    return ptr;
  },

  WebSocketBridgeClose__deps: ['$WebSocketBridgeState'],
  WebSocketBridgeClose: function (handle) {
    var entry = WebSocketBridgeState.sockets[handle];
    if (!entry) { return; }
    try {
      if (entry.socket && entry.state !== 2) { entry.socket.close(1000, 'bye'); }
    } catch (e) {
      // closing a socket that never opened throws in some browsers
    }
    entry.state = 2;
    if (!entry.closeReason) { entry.closeReason = 'Closed locally'; }
    entry.inbox = [];
    delete WebSocketBridgeState.sockets[handle];
  },
});
