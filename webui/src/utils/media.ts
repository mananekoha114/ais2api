import { onBeforeUnmount, onMounted, ref, type Ref } from 'vue'

export function useMediaQuery(query: string): Ref<boolean> {
  const list = window.matchMedia(query)
  const matches = ref(list.matches)
  const update = (event: MediaQueryListEvent) => (matches.value = event.matches)
  onMounted(() => list.addEventListener('change', update))
  onBeforeUnmount(() => list.removeEventListener('change', update))
  return matches
}

/** Re-runs `task` every `ms` while the page is visible; pauses in background tabs. */
export function usePolling(task: (signal: AbortSignal) => unknown, ms: number) {
  let timer: ReturnType<typeof setInterval> | undefined
  let controller: AbortController | null = null
  let inFlight = false

  const run = () => {
    if (inFlight || !controller || controller.signal.aborted) return
    inFlight = true
    let result: unknown
    try {
      result = task(controller.signal)
    } catch (error) {
      inFlight = false
      throw error
    }
    Promise.resolve(result)
      .catch(() => {})
      .finally(() => {
        inFlight = false
      })
  }

  const start = () => {
    stop()
    timer = setInterval(() => {
      if (document.visibilityState === 'visible') run()
    }, ms)
  }

  const stop = () => {
    if (timer !== undefined) {
      clearInterval(timer)
      timer = undefined
    }
  }

  const onVisible = () => {
    if (document.visibilityState === 'visible') run()
  }

  onMounted(() => {
    controller = new AbortController()
    start()
    document.addEventListener('visibilitychange', onVisible)
  })

  onBeforeUnmount(() => {
    stop()
    document.removeEventListener('visibilitychange', onVisible)
    controller?.abort()
    controller = null
  })
}
