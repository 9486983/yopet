namespace AgentHooksPlugin;

/// <summary>写入 opencode 的原生 JS hook 脚本（版本见脚本头注释），与 C# 逻辑分离便于独立审阅。</summary>
internal static class OpencodeHookScript
{
    internal const string PluginScriptContent = """
        // yopet-opencode-hook v3
        // Installed by the yopet AgentHooksPlugin. Writes agent events and reads yopet prompt replies.
        import { appendFile, mkdir, readFile } from "node:fs/promises"
        import { homedir } from "node:os"
        import { join } from "node:path"

        const configRoot = process.env.XDG_CONFIG_HOME
          ? join(process.env.XDG_CONFIG_HOME, "opencode")
          : join(homedir(), ".config", "opencode")
        const logFile = join(configRoot, "yopet-hooks.jsonl")
        const replyFile = join(configRoot, "yopet-hooks-replies.jsonl")

        const clean = (value) => String(value ?? "").replace(/[\t\r\n]+/g, " ").trim()

        async function emit(event, project, extra = "") {
          try {
            await mkdir(configRoot, { recursive: true })
            const line = [Date.now(), event, clean(project), clean(extra)].join("\t") + "\n"
            await appendFile(logFile, line, "utf8")
          } catch {}
        }

        async function emitJson(event, project, payload) {
          await emit(event, project, JSON.stringify(payload ?? {}))
        }

        async function lastAssistantText(client, sessionID) {
          if (!sessionID) return ""
          try {
            const result = await client.session.messages({ path: { id: sessionID } })
            const messages = result?.data ?? result
            if (!Array.isArray(messages)) return ""
            for (let i = messages.length - 1; i >= 0; i--) {
              const message = messages[i]
              if (message?.info?.role !== "assistant") continue
              const text = (message.parts ?? [])
                .filter((part) => part?.type === "text" && !part.synthetic && !part.ignored)
                .map((part) => part.text ?? "")
                .join(" ")
                .trim()
              if (text) return text
            }
          } catch {}
          return ""
        }

        async function readReply(id) {
          try {
            const text = await readFile(replyFile, "utf8")
            for (const line of text.split("\n")) {
              if (!line.trim()) continue
              try {
                const value = JSON.parse(line)
                if (value?.id === id) return value
              } catch {}
            }
          } catch {}
          return null
        }

        async function waitForReply(id, timeoutMs) {
          const started = Date.now()
          while (Date.now() - started < timeoutMs) {
            const reply = await readReply(id)
            if (reply) return reply
            await new Promise((resolve) => setTimeout(resolve, 250))
          }
          return null
        }

        async function postJson(serverUrl, directory, path, body) {
          const headers = { "content-type": "application/json" }
          if (directory) headers["x-opencode-directory"] = encodeURIComponent(directory)
          const response = await fetch(new URL(path, serverUrl), {
            method: "POST",
            headers,
            body: JSON.stringify(body),
          })
          if (!response.ok) throw new Error("HTTP " + response.status)
          return response
        }

        const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

        function makeAttempt(attempts, resolved, id) {
          return async (name, fn) => {
            try {
              await fn()
              await delay(350)
              if (resolved.has(id)) {
                attempts.push([name, "ok"])
                return true
              }
              attempts.push([name, "no-event"])
            } catch (error) {
              attempts.push([name, String(error?.message ?? error)])
            }
            return false
          }
        }

        async function replyPermission(client, serverUrl, directory, request, resolved) {
          const reply = request?.reply === "always" ? "always" : request?.reply === "once" ? "once" : "reject"
          const attempts = []
          const tryStep = makeAttempt(attempts, resolved, request.id)

          if (await tryStep("client.v1", async () => {
            if (typeof client.postSessionIdPermissionsPermissionId !== "function") throw new Error("missing")
            await client.postSessionIdPermissionsPermissionId({
              path: { id: request.sessionID, permissionID: request.id },
              body: { response: reply },
            })
          })) return { ok: true, attempts }

          if (serverUrl && request.sessionID && await tryStep("http.v1", () =>
            postJson(serverUrl, directory, `/session/${encodeURIComponent(request.sessionID)}/permissions/${encodeURIComponent(request.id)}`, { response: reply })
          )) return { ok: true, attempts }

          if (serverUrl && request.sessionID && await tryStep("http.v2", () =>
            postJson(serverUrl, directory, `/api/session/${encodeURIComponent(request.sessionID)}/permission/${encodeURIComponent(request.id)}/reply`, { reply })
          )) return { ok: true, attempts }

          if (serverUrl && await tryStep("http.legacy", () =>
            postJson(serverUrl, directory, `/permission/${encodeURIComponent(request.id)}/reply`, { reply })
          )) return { ok: true, attempts }

          if (await tryStep("client.v2", async () => {
            if (typeof client.permission?.reply !== "function") throw new Error("missing")
            await client.permission.reply({ requestID: request.id, reply })
          })) return { ok: true, attempts }

          return { ok: false, attempts }
        }

        async function replyQuestion(client, serverUrl, directory, request, resolved) {
          const answers = request?.answers ?? []
          const attempts = []
          const tryStep = makeAttempt(attempts, resolved, request.id)

          if (serverUrl && request.sessionID && await tryStep("http.v2", () =>
            postJson(serverUrl, directory, `/api/session/${encodeURIComponent(request.sessionID)}/question/${encodeURIComponent(request.id)}/reply`, { answers })
          )) return { ok: true, attempts }

          if (serverUrl && await tryStep("http.v1", () =>
            postJson(serverUrl, directory, `/question/${encodeURIComponent(request.id)}/reply`, { answers })
          )) return { ok: true, attempts }

          if (await tryStep("client.v2", async () => {
            if (typeof client.question?.reply !== "function") throw new Error("missing")
            await client.question.reply({ requestID: request.id, answers })
          })) return { ok: true, attempts }

          return { ok: false, attempts }
        }

        async function rejectQuestion(client, serverUrl, directory, request, resolved) {
          const attempts = []
          const tryStep = makeAttempt(attempts, resolved, request.id)

          if (serverUrl && request.sessionID && await tryStep("http.v2", () =>
            postJson(serverUrl, directory, `/api/session/${encodeURIComponent(request.sessionID)}/question/${encodeURIComponent(request.id)}/reject`, {})
          )) return { ok: true, attempts }

          if (serverUrl && await tryStep("http.v1", () =>
            postJson(serverUrl, directory, `/question/${encodeURIComponent(request.id)}/reject`, {})
          )) return { ok: true, attempts }

          if (await tryStep("client.v2", async () => {
            if (typeof client.question?.reject !== "function") throw new Error("missing")
            await client.question.reject({ requestID: request.id })
          })) return { ok: true, attempts }

          return { ok: false, attempts }
        }

        export const YopetHooks = async ({ client, directory, serverUrl }) => {
          const project = clean(directory ?? "").split(/[\\/]/).filter(Boolean).pop() ?? ""
          void emitJson("yopet_plugin_init", project, {
            serverUrl: String(serverUrl ?? ""),
            directory: clean(directory ?? ""),
            client_v1_permission: typeof client.postSessionIdPermissionsPermissionId,
            client_v2_permission: typeof client.permission?.reply,
            client_v2_question: typeof client.question?.reply,
          })
          const childSessions = new Set()
          const pending = new Set()
          const resolvedPermissions = new Set()
          const resolvedQuestions = new Set()

          async function handlePermission(permission) {
            if (!permission?.id || pending.has("p:" + permission.id)) return
            pending.add("p:" + permission.id)
            try {
              const reply = await waitForReply(permission.id, 30 * 60 * 1000)
              if (!reply) return
              const value = reply.action === "reject" || reply.reply === "reject"
                ? "reject"
                : reply.reply
              const result = await replyPermission(client, serverUrl, directory, { ...permission, reply: value }, resolvedPermissions)
              await emitJson("permission_reply_debug", project, { id: permission.id, reply: value, ...result })
            } finally {
              pending.delete("p:" + permission.id)
            }
          }

          async function handleQuestion(question) {
            if (!question?.id || pending.has("q:" + question.id)) return
            pending.add("q:" + question.id)
            try {
              const reply = await waitForReply(question.id, 30 * 60 * 1000)
              if (!reply) return
              const result = reply.action === "reject"
                ? await rejectQuestion(client, serverUrl, directory, question, resolvedQuestions)
                : await replyQuestion(client, serverUrl, directory, { ...question, answers: reply.answers ?? [] }, resolvedQuestions)
              await emitJson("question_reply_debug", project, { id: question.id, action: reply.action, ...result })
            } finally {
              pending.delete("q:" + question.id)
            }
          }

          return {
            event: async ({ event }) => {
              switch (event?.type) {
                case "session.created": {
                  const info = event.properties?.info
                  if (!info?.id) break
                  if (info.parentID) childSessions.add(info.id)
                  else await emit("session_start", project)
                  break
                }
                case "session.idle": {
                  const sessionID = event.properties?.sessionID
                  if (!sessionID || childSessions.has(sessionID)) break
                  await emit("stop", project, await lastAssistantText(client, sessionID))
                  break
                }
                case "session.status": {
                  const sessionID = event.properties?.sessionID
                  const status = event.properties?.status?.type
                  if (!sessionID || childSessions.has(sessionID)) break
                  if (status === "busy" || status === "retry") await emit("working", project)
                  break
                }
                case "permission.asked":
                case "permission.updated": {
                  const permission = event.properties
                  if (!permission?.id || childSessions.has(permission.sessionID)) break
                  await emitJson("permission_asked", project, permission)
                  void handlePermission(permission)
                  break
                }
                case "permission.v2.asked": {
                  const permission = event.properties
                  if (!permission?.id || childSessions.has(permission.sessionID)) break
                  const normalized = {
                    ...permission,
                    permission: permission.action,
                    patterns: permission.resources ?? [],
                    always: permission.save ?? [],
                  }
                  await emitJson("permission_asked", project, normalized)
                  void handlePermission(normalized)
                  break
                }
                case "question.asked": {
                  const question = event.properties
                  if (!question?.id || childSessions.has(question.sessionID)) break
                  await emitJson("question_asked", project, question)
                  void handleQuestion(question)
                  break
                }
                case "question.v2.asked": {
                  const question = event.properties
                  if (!question?.id || childSessions.has(question.sessionID)) break
                  await emitJson("question_asked", project, question)
                  void handleQuestion(question)
                  break
                }
                case "permission.replied":
                case "permission.v2.replied": {
                  const requestID = event.properties?.requestID
                  if (requestID) resolvedPermissions.add(requestID)
                  await emit("permission_replied", project)
                  break
                }
                case "question.replied":
                case "question.v2.replied": {
                  const requestID = event.properties?.requestID
                  if (requestID) resolvedQuestions.add(requestID)
                  await emit("question_replied", project)
                  break
                }
                case "question.rejected":
                case "question.v2.rejected": {
                  const requestID = event.properties?.requestID
                  if (requestID) resolvedQuestions.add(requestID)
                  await emit("question_rejected", project)
                  break
                }
              }
            },

            "tool.execute.after": async (input, output) => {
              const tool = input?.tool ?? ""
              const args = input?.args ?? {}
              if (tool === "bash") {
                await emit("bash", project, args.command ?? output?.title ?? "")
              } else if (["write", "edit", "patch", "multiedit"].includes(tool)) {
                await emit("file", project, args.filePath ?? args.path ?? args.file ?? output?.title ?? "")
              }
            },
          }
        }
        """;
}

