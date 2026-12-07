// Self-hosted model chat lab (Qwen4 via Ollama on Cloud Run).
// Streams SSE events from POST /ai-experiments/chat and renders incremental reply text.
(function () {
    "use strict";

    const section = document.querySelector("[data-ai-lab-ollama-chat]");
    if (!section) {
        return;
    }

    const input = section.querySelector("#lab-ollama-input");
    const sendButton = section.querySelector("#lab-ollama-send");
    const cancelButton = section.querySelector("#lab-ollama-cancel");
    const statusEl = section.querySelector("#lab-ollama-status");
    const replyEl = section.querySelector("#lab-ollama-reply");
    const usageEl = section.querySelector("#lab-ollama-usage");
    const antiForgeryTokenInput = section.querySelector("input[name='__RequestVerificationToken']");

    if (!input || !sendButton || !cancelButton || !statusEl || !replyEl || !usageEl) {
        return;
    }

    const antiForgeryToken =
        antiForgeryTokenInput instanceof HTMLInputElement ? antiForgeryTokenInput.value : "";

    let activeController = null;

    function setStatus(message, isError) {
        statusEl.textContent = message || "";
        statusEl.classList.toggle("policy-note-error", Boolean(isError));
    }

    function setStreaming(isStreaming) {
        sendButton.disabled = isStreaming;
        cancelButton.disabled = !isStreaming;
        input.disabled = isStreaming;
    }

    function appendReplyContent(content) {
        replyEl.textContent += content;
    }

    function resetReply() {
        replyEl.textContent = "";
        usageEl.textContent = "";
    }

    // Parses one SSE block ("event: x\ndata: y") into { event, data }.
    function parseSseBlock(block) {
        let eventName = "message";
        const dataLines = [];

        block.split("\n").forEach(line => {
            if (line.startsWith("event:")) {
                eventName = line.slice("event:".length).trim();
            } else if (line.startsWith("data:")) {
                dataLines.push(line.slice("data:".length).trim());
            }
        });

        if (dataLines.length === 0) {
            return { event: eventName, data: null };
        }

        try {
            return { event: eventName, data: JSON.parse(dataLines.join("\n")) };
        } catch (error) {
            return { event: eventName, data: null };
        }
    }

    async function startStream() {
        const message = input.value.trim();
        if (message.length === 0) {
            setStatus("Type a message first.", true);
            return;
        }

        resetReply();
        setStreaming(true);
        setStatus("Waiting for the model…");

        activeController = new AbortController();

        let response;
        try {
            response = await fetch("/ai-experiments/chat", {
                method: "POST",
                signal: activeController.signal,
                headers: {
                    "Content-Type": "application/x-www-form-urlencoded",
                    "X-Requested-With": "XMLHttpRequest"
                },
                body: new URLSearchParams({
                    message: message,
                    __RequestVerificationToken: antiForgeryToken
                })
            });
        } catch (error) {
            if (error && error.name === "AbortError") {
                setStatus("Cancelled.");
            } else {
                setStatus("Network error — could not reach the chat endpoint.", true);
            }
            setStreaming(false);
            activeController = null;
            return;
        }

        if (!response.ok) {
            let detail = "";
            try {
                detail = (await response.text()).trim();
            } catch (error) {
                // Body already consumed or unavailable; fall back to the status code.
            }

            const fallback =
                response.status === 429 ? "Rate limit or daily quota reached. Try again later."
                : response.status === 403 ? "Admin access required."
                : response.status === 401 ? "Sign-in required."
                : response.status === 413 ? "Message is too long."
                : response.status === 404 ? "Chat is not available."
                : `Request failed (HTTP ${response.status}).`;

            setStatus(detail ? `${fallback} (${detail})` : fallback, true);
            setStreaming(false);
            activeController = null;
            return;
        }

        if (!response.body) {
            setStatus("Streaming is not supported in this browser.", true);
            setStreaming(false);
            activeController = null;
            return;
        }

        const reader = response.body.getReader();
        const decoder = new TextDecoder();
        let buffer = "";
        let streamCompleted = false;

        function handleBlock(block) {
            const parsed = parseSseBlock(block);

            if (parsed.event === "chunk" && parsed.data && typeof parsed.data.content === "string") {
                appendReplyContent(parsed.data.content);
                setStatus("Streaming…");
            } else if (parsed.event === "done" && parsed.data) {
                streamCompleted = true;
                const usageParts = [];
                if (typeof parsed.data.promptTokens === "number") {
                    usageParts.push(`prompt tokens: ${parsed.data.promptTokens}`);
                }
                if (typeof parsed.data.completionTokens === "number") {
                    usageParts.push(`completion tokens: ${parsed.data.completionTokens}`);
                }
                usageEl.textContent = usageParts.length > 0 ? usageParts.join(" · ") : "";
                setStatus(replyEl.textContent.length > 0 ? "Done." : "The model returned an empty reply.");
            } else if (parsed.event === "error") {
                streamCompleted = true;
                setStatus("The model failed to answer. Try again shortly.", true);
            }
        }

        try {
            for (;;) {
                const { value, done } = await reader.read();
                if (done) {
                    break;
                }

                buffer += decoder.decode(value, { stream: true });

                let separatorIndex;
                while ((separatorIndex = buffer.indexOf("\n\n")) >= 0) {
                    const block = buffer.slice(0, separatorIndex);
                    buffer = buffer.slice(separatorIndex + 2);
                    if (block.trim().length > 0) {
                        handleBlock(block);
                    }
                }
            }

            // Flush any trailing decoder state and final partial block.
            buffer += decoder.decode();
            if (buffer.trim().length > 0) {
                handleBlock(buffer);
            }

            if (!streamCompleted) {
                setStatus("The connection ended before the model finished.", true);
            }
        } catch (error) {
            if (error && error.name === "AbortError") {
                setStatus("Cancelled.");
            } else {
                setStatus("Connection to the model was interrupted.", true);
            }
        } finally {
            setStreaming(false);
            activeController = null;
        }
    }

    sendButton.addEventListener("click", startStream);

    cancelButton.addEventListener("click", () => {
        if (activeController) {
            activeController.abort();
        }
    });
})();
