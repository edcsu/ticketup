"use client"

import { useEffect, useRef, useState } from "react"
import jsQR from "jsqr"
import { CameraIcon } from "lucide-react"
import { Button } from "@/components/ui/button"

/** How long to ignore a code we just read, so holding a ticket still doesn't scan it twice. */
const sameCodePause = 5_000

/** Reads QR codes with the camera. Browsers only allow the camera over HTTPS or on localhost. */
export function Scanner({ onCode }: { onCode: (code: string) => void }) {
  const video = useRef<HTMLVideoElement>(null)
  const send = useRef(onCode)
  const [on, setOn] = useState(false)
  const [problem, setProblem] = useState("")
  useEffect(() => {
    send.current = onCode
  })

  useEffect(() => {
    if (!on) return
    let stream: MediaStream | undefined
    let stopped = false
    let last = { code: "", at: 0 }
    const canvas = document.createElement("canvas")
    const picture = canvas.getContext("2d", { willReadFrequently: true })!

    const look = () => {
      const v = video.current
      if (!v?.videoWidth) return
      const scale = Math.min(1, 640 / v.videoWidth)
      canvas.width = v.videoWidth * scale
      canvas.height = v.videoHeight * scale
      picture.drawImage(v, 0, 0, canvas.width, canvas.height)
      const { data, width, height } = picture.getImageData(0, 0, canvas.width, canvas.height)
      const code = jsQR(data, width, height, { inversionAttempts: "dontInvert" })?.data
      if (!code || (code === last.code && Date.now() - last.at < sameCodePause)) return
      last = { code, at: Date.now() }
      send.current(code)
    }
    const timer = setInterval(look, 200)

    const start = async () => {
      try {
        stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: "environment" } })
        if (stopped) return stream.getTracks().forEach((t) => t.stop())
        video.current!.srcObject = stream
        await video.current!.play()
      } catch {
        if (stopped) return
        setProblem("We can't use the camera. Allow it in your browser, or type the code instead.")
        setOn(false)
      }
    }
    void start()
    return () => {
      stopped = true
      clearInterval(timer)
      stream?.getTracks().forEach((t) => t.stop())
    }
  }, [on])

  if (!on)
    return (
      <div className="grid gap-2">
        <Button size="lg" className="h-14 text-base" onClick={() => { setProblem(""); setOn(true) }}>
          <CameraIcon /> Scan with the camera
        </Button>
        {problem && <p role="alert" className="text-sm text-destructive">{problem}</p>}
      </div>
    )
  return (
    <div className="grid gap-2">
      <video ref={video} muted playsInline className="aspect-square w-full rounded-xl bg-black object-cover" />
      <Button variant="outline" onClick={() => setOn(false)}>
        Stop the camera
      </Button>
    </div>
  )
}
