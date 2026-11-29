mergeInto(LibraryManager.library, {
  $WebGLBridgeInternal: {
    initialized: false,
    armedText: "",

    init: function () {
      if (WebGLBridgeInternal.initialized) return;
      WebGLBridgeInternal.initialized = true;

      var handleGestureCopy = function () {
        if (WebGLBridgeInternal.armedText) {
          WebGLBridgeInternal.writeClipboard(WebGLBridgeInternal.armedText);
        }
      };

      window.addEventListener("pointerup", handleGestureCopy, true);
      window.addEventListener("touchend", handleGestureCopy, true);
    },

    writeClipboard: function (text) {
      if (!text) return false;

      var legacySuccess = false;
      try {
        var ta = document.createElement("textarea");
        ta.value = text;
        ta.setAttribute("readonly", "");
        ta.style.position = "fixed";
        ta.style.top = "-9999px";
        ta.style.left = "-9999px";
        ta.style.opacity = "0";
        ta.style.pointerEvents = "none";
        document.body.appendChild(ta);
        ta.focus({ preventScroll: true });
        ta.select();
        ta.setSelectionRange(0, ta.value.length);
        legacySuccess = document.execCommand("copy");
        document.body.removeChild(ta);
      } catch (e) {
        legacySuccess = false;
      }

      if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
        try {
          navigator.clipboard.writeText(text).catch(function () {});
        } catch (e2) {}
      }

      return legacySuccess;
    }
  },

  WebGLBridge_SetArmedCopyText__deps: ['$UTF8ToString', '$WebGLBridgeInternal'],
  WebGLBridge_SetArmedCopyText: function (textPtr) {
    WebGLBridgeInternal.init();
    WebGLBridgeInternal.armedText = textPtr ? UTF8ToString(textPtr) : "";
  },

  WebGLBridge_CopyToClipboard__deps: ['$UTF8ToString', '$WebGLBridgeInternal'],
  WebGLBridge_CopyToClipboard: function (textPtr) {
    WebGLBridgeInternal.init();
    var text = textPtr ? UTF8ToString(textPtr) : "";
    if (!text) return;
    WebGLBridgeInternal.writeClipboard(text);
  },

  WebGLBridge_QuitToPlayOverlay: function () {
    if (document.fullscreenElement && typeof document.exitFullscreen === "function") {
      try {
        document.exitFullscreen().catch(function () {});
      } catch (e) {}
    }

    setTimeout(function () {
      if (typeof window.unityEnterWebStopState === "function") {
        window.unityEnterWebStopState();
      }
    }, 20);
  }
});
