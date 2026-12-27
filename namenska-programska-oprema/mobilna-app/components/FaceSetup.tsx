import { useEffect, useRef, useState } from 'react'
import { ActivityIndicator, ScrollView, StyleSheet, Text, TouchableOpacity, View } from 'react-native'
import { CameraView, useCameraPermissions } from 'expo-camera'
import { CONFIG } from '../app/config'

const POSES = [
  'Poglej naravnost v kamero',
  'Poglej naravnost v kamero',
  'Rahlo obrni glavo v levo',
  'Še malo v levo',
  'Rahlo obrni glavo v desno',
  'Še malo v desno',
  'Rahlo dvigni brado',
  'Rahlo spusti brado',
  'Rahlo nagni glavo',
  'Spet naravnost in se nasmehni',
]
const SECONDS_BETWEEN_PHOTOS = 2

const STEPS: Record<string, string> = {
  priprava: 'Priprava fotografij...',
  augmentacija: 'Porazdeljena augmentacija na gruči...',
  profil: 'Ustvarjanje profila obraza...',
  ucenje: 'Porazdeljeno iskanje parametrov modela...',
}

type Job = {
  status: 'queued' | 'running' | 'done' | 'failed'
  step: string | null
  output: string
  error: string | null
  profile_saved: boolean
}

const wait = (ms: number) => new Promise(resolve => setTimeout(resolve, ms))

type Props = { email: string; password: string; onFinish: () => void }

export default function FaceSetup({ email, password, onFinish }: Props) {
  const [permission, requestPermission] = useCameraPermissions()
  const cameraRef = useRef<CameraView>(null)
  const mounted = useRef(true)
  const cameraReady = useRef(false)
  const [capturing, setCapturing] = useState(false)
  const [processing, setProcessing] = useState(false)
  const [taken, setTaken] = useState(0)
  const [job, setJob] = useState<Job | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
    }
  }, [])

  const upload = async (images: string[]) => {
    const response = await fetch(`${CONFIG.API_URL}/face-enroll`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email, password, images }),
    })
    const data = await response.json()
    if (!response.ok) throw new Error(data.error || 'Napaka pri pošiljanju fotografij.')

    while (mounted.current) {
      await wait(1500)
      const statusResponse = await fetch(`${CONFIG.API_URL}/processing/jobs/${data.jobId}`)
      const current = await statusResponse.json()
      if (!statusResponse.ok) throw new Error(current.error || 'Opravilo ni najdeno.')
      if (!mounted.current) return
      setJob(current)
      if (current.status === 'done' || current.status === 'failed') return
    }
  }

  const setUp = async () => {
    setError('')
    setJob(null)
    setTaken(0)

    const granted = permission?.granted || (await requestPermission()).granted
    if (!granted) {
      setError('Brez dovoljenja za kamero 2FA ni mogoče vzpostaviti.')
      return
    }

    cameraReady.current = false
    setCapturing(true)
    try {
      const images: string[] = []
      while (images.length < POSES.length) {
        await wait(SECONDS_BETWEEN_PHOTOS * 1000)
        if (!mounted.current) return
        if (!cameraReady.current) continue
        const photo = await cameraRef.current?.takePictureAsync({ base64: true, quality: 0.4, shutterSound: false })
        if (!photo?.base64) throw new Error('Fotografije ni bilo mogoče zajeti.')
        images.push(photo.base64)
        setTaken(images.length)
      }

      setCapturing(false)
      setProcessing(true)
      await upload(images)
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : 'Napaka pri vzpostavljanju 2FA.')
    } finally {
      setCapturing(false)
      setProcessing(false)
    }
  }

  const done = Boolean(job?.profile_saved)

  return (
    <View style={styles.container}>
      <Text style={styles.title}>Račun ustvarjen</Text>
      <Text style={styles.sub}>Vzpostavite še prijavo z obrazom (2FA).</Text>

      {capturing && (
        <>
          <CameraView
            ref={cameraRef}
            style={styles.camera}
            facing="front"
            onCameraReady={() => { cameraReady.current = true }}
          />
          <Text style={styles.hint}>{POSES[Math.min(taken, POSES.length - 1)]}</Text>
          <Text style={styles.sub}>Fotografija {Math.min(taken + 1, POSES.length)} od {POSES.length}</Text>
        </>
      )}

      {processing && (
        <>
          <ActivityIndicator color="#ff6b35" />
          <Text style={styles.sub}>{(job?.step && STEPS[job.step]) || 'Čakam na gručo...'}</Text>
        </>
      )}

      {done && <Text style={styles.hint}>2FA je vzpostavljen.</Text>}
      {(error || job?.error) ? <Text style={styles.error}>{error || job?.error}</Text> : null}

      {job?.output ? (
        <ScrollView style={styles.log} contentContainerStyle={styles.logContent}>
          <Text style={styles.logText}>{job.output}</Text>
        </ScrollView>
      ) : null}

      {!capturing && !processing && !done && (
        <TouchableOpacity style={styles.button} onPress={setUp}>
          <Text style={styles.buttonText}>Vzpostavi 2FA</Text>
        </TouchableOpacity>
      )}

      <TouchableOpacity onPress={onFinish}>
        <Text style={styles.link}>Nadaljuj na prijavo</Text>
      </TouchableOpacity>
    </View>
  )
}

const styles = StyleSheet.create({
  container: { flex: 1, backgroundColor: '#0a0a0a', padding: 24, paddingTop: 56, gap: 14 },
  title: { color: '#fff', fontSize: 26, fontWeight: '900' },
  sub: { color: 'rgba(255,255,255,0.6)', fontSize: 14, textAlign: 'center' },
  camera: { width: '100%', aspectRatio: 3 / 4, borderRadius: 16, overflow: 'hidden' },
  hint: { color: '#ff6b35', fontSize: 18, fontWeight: '800', textAlign: 'center' },
  error: { color: '#ff8a80', fontSize: 14, textAlign: 'center' },
  log: { flex: 1, backgroundColor: '#111', borderRadius: 12 },
  logContent: { padding: 12 },
  logText: { color: '#bbb', fontSize: 11, fontFamily: 'monospace' },
  button: { backgroundColor: '#ff6b35', paddingVertical: 16, borderRadius: 14, alignItems: 'center' },
  buttonText: { color: '#fff', fontSize: 16, fontWeight: '800' },
  link: { color: '#ff6b35', fontSize: 15, fontWeight: '700', textAlign: 'center', paddingVertical: 8 },
})
