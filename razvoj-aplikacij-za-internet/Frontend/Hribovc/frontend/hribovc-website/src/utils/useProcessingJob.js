import { useCallback, useEffect, useRef, useState } from 'react'
import { apiUrl } from './api'

const wait = (ms) => new Promise(resolve => setTimeout(resolve, ms))

// Zazene opravilo na gruci in ga spremlja, dokler se ne konca.
export function useProcessingJob() {
  const [job, setJob] = useState(null)
  const [running, setRunning] = useState(false)
  const mounted = useRef(true)

  useEffect(() => {
    mounted.current = true
    return () => { mounted.current = false }
  }, [])

  const start = useCallback(async (path, body = {}) => {
    setRunning(true)
    setJob({ status: 'queued', step: null, output: '' })

    try {
      const response = await fetch(apiUrl(path), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      })
      const data = await response.json()
      if (!response.ok) throw new Error(data.error || 'Napaka pri zagonu programa.')

      while (mounted.current) {
        await wait(1500)
        const statusResponse = await fetch(apiUrl(`/processing/jobs/${data.jobId}`))
        const current = await statusResponse.json()
        if (!statusResponse.ok) throw new Error(current.error || 'Opravilo ni najdeno.')
        if (!mounted.current) return
        setJob(current)
        if (current.status === 'done' || current.status === 'failed') return
      }
    } catch (error) {
      setJob(previous => ({ ...previous, status: 'failed', error: error.message }))
    } finally {
      if (mounted.current) setRunning(false)
    }
  }, [])

  return { job, running, start }
}
